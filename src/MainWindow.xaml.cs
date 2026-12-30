using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VTrack.Storage;
using VTrack.Archive;
using VTrack.Capture;
using VTrack.Ui;

namespace VTrack;

public partial class MainWindow : Window
{
    readonly Store store;
    readonly Api api;
    readonly Vault vault;
    readonly Sync sync;
    readonly MonitorLoop loop;
    readonly Overlay overlay;
    readonly ResultStatus result = new();
    readonly CancellationTokenSource lifetime = new();
    readonly DispatcherTimer hudTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly string sessionId = Guid.NewGuid().ToString("N");
    readonly bool test;
    volatile Catalog catalog;
    volatile Preferences preferences;
    List<Row> history = [], inbox = [];
    string? group;
    int page;
    bool ready, switching, descending = true, closing, closed;
    readonly int[] periods = [0,0];
    Row? detail;
    IntPtr handle;
    bool editAccount;
    internal MainWindow(Store data,bool forTest = false,Api? client = null,IAppUpdates? updater = null,
        Func<bool>? isGameRunning = null)
    {
        store = data; test = forTest;
        preferences = store.Settings;
        catalog = store.Songs();
        api = client ?? new();
        vault = new(store);
        sync = new(store,api,vault);
        Palette.Apply(store.Dark);
        InitializeComponent();
        updates = updater ?? (test ? null : new AppUpdates());
        gameRunning = isGameRunning ?? (() => Desktop.FindGame() != 0);
        AppVersion.Text = $"VTrack v{AppUpdates.Version}";
        overlay = new() { Jackets = store.Jackets };
        loop = new MonitorLoop(() => catalog,() => preferences,OnFrame,OnSave,leaveResult:store.LeaveResult,
            requestBorderless:() => Dispatcher.InvokeAsync(GameCapture.RequestBorderless).Task.Unwrap(),logRoot:store.Root);
        sync.StatusChanged += UploadChanged;
        SourceInitialized += (_,_) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            if (!test) HwndSource.FromHwnd(handle)?.AddHook(ShortcutHook);
            Desktop.DarkTitle(handle,store.Dark);
        };
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Width,work.Width);
        Height = Math.Min(Height,work.Height);
        PreviewKeyDown += Keys;
        Closing += ClosingWindow;
        hudTimer.Tick += (_,_) => { UpdateShortcut(); DrawOverlay(); };
        toastTimer.Tick += (_,_) => { Toast.Visibility = Visibility.Collapsed; toastTimer.Stop(); };
        refreshTimer.Tick += (_,_) => { if (page < 2 && periods[page] > 0) FilterPage(); };
        InitSettings();
        ImageFilter.IncludeReview();
        PlayFilter.Changed += RefreshHistory;
        TrendFilter.Changed += RefreshTrend;
        ImageFilter.Changed += RefreshGallery;
        Chart.Picked += SelectPoint;
        ImageOrder.ItemsSource = new[] { "최신순","오래된 순" };
        ImageOrder.SelectedIndex = 0;
        AllImages.IsChecked = true;
        LoadCatalog();
        ApplySettings();
        bool connected = preferences.Profile > 0 && (test || vault.Migrate(preferences.Profile));
        ready = true;
        if (connected) EnterApp();
        else StartSetup(false,false);
        Loaded += (_,_) =>
        {
            if (updates != null) StartUpdateCheck(false);
            if (test) return;
            hudTimer.Start();
            refreshTimer.Start();
            if (connected) BeginServices();
            if (store.Backup != null) Notify("이전 기록을 백업하고 새 버전으로 옮겼습니다.");
        };
    }

    static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    void LoadCatalog()
    {
        foreach (var bar in new[] { PlayFilter, TrendFilter, ImageFilter }) bar.Load(catalog);
        CatalogState.Text = $"수록곡 {catalog.Songs.Length:N0}곡    재킷 {store.Jackets.Count:N0}장";
    }
    void ResizeSurface(object sender,SizeChangedEventArgs e)
    {
        double scale = Math.Min(1,Math.Min(e.NewSize.Width / 1120,e.NewSize.Height / 690));
        if (scale > 0 && Surface != null)
            Surface.LayoutTransform = scale >= 1 ? Transform.Identity : new ScaleTransform(scale,scale);
    }
    void Notify(string text)
    {
        if (closing) return;
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        toastTimer.Stop(); toastTimer.Start();
    }
    void ProblemMessage(string message,string action = "설정 열기")
    {
        if (message.StartsWith("게임 화면") && store.NeedsKey(preferences.Profile)) return;
        Problem.Text = message;
        ProblemBar.Visibility = ShowWhen(message.Length > 0);
        Fix.Content = action;
    }
    void FixProblem(object sender,RoutedEventArgs e)
    {
        if (store.NeedsKey(preferences.Profile)) ReplaceAccount(sender,e);
        else if (Problem.Text.StartsWith("게임 화면")) GoToSetting(CaptureMethod);
        else GoToSetting(LimitInput);
    }
    void Keys(object sender,KeyEventArgs e)
    {
        if (NotesPanel.IsVisible)
        {
            if (e.Key == Key.Escape) { HideNotes(sender,e); e.Handled = true; }
            return;
        }
        if (editingKey) { CaptureShortcut(e); return; }
        if (Viewer.IsVisible)
        {
            if (e.Key == Key.Escape) CloseViewer(sender,e);
            else if (e.Key == Key.Left) PreviousCapture(sender,e);
            else if (e.Key == Key.Right) NextCapture(sender,e);
            else return;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (Details.IsVisible) CloseDetails(sender,e);
            else if (Setup.IsVisible && editAccount && Connect.IsEnabled) BackToAccount(sender,e);
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && Main.IsVisible && !Details.IsVisible)
        {
            var box = page switch { 0 => PlayFilter.Query,1 => TrendFilter.Query,2 => CorrectionSearch,3 => ImageFilter.Query,_ => null };
            if (box == null) return;
            box.Focus(); box.SelectAll(); e.Handled = true;
        }
    }
    void EnterApp()
    {
        Main.Visibility = Visibility.Visible; Main.IsEnabled = true;
        Setup.Visibility = Visibility.Collapsed;
        Connect.IsDefault = false;
        editAccount = false;
        ApplySettings();
        NoticeBar.Visibility = RetryPrompt.Visibility = Visibility.Collapsed;
        Reload();
        CheckReviewPrompt(AppUpdates.Version,AppUpdates.RecognitionRelease);
        HomeTab.IsChecked = true;
        if (store.NeedsKey(preferences.Profile)) ProblemMessage("인증 파일을 다시 선택해 주세요.","파일 교체");
    }
    void Navigate(object sender,RoutedEventArgs e)
    {
        if (!ready || sender is not RadioButton button || !int.TryParse(button.Tag?.ToString(), out page)) return;
        var pages = new FrameworkElement[] { History,Growth,Reviews,Gallery,Settings };
        for (int i = 0; i < pages.Length; i++) pages[i].Visibility = ShowWhen(page == i);
        Heading.Text = new[] { "플레이 기록","성장 추이","검토함","캡처본","설정" }[page];
        Periods.Visibility = ShowWhen(page <= 1);
        GalleryActions.Visibility = ShowWhen(page == 3);
        ReviewActions.Visibility = ShowWhen(page == 2);
        if (page <= 1)
        {
            switching = true;
            ((RadioButton)((StackPanel)Periods.Child).Children[periods[page]]).IsChecked = true;
            switching = false;
        }
        FilterPage();
    }
    void ResetEmpty(object sender,RoutedEventArgs e)
    {
        if (page == 3)
        {
            ImageFilter.Reset(false);
            AllImages.IsChecked = true;
            RefreshGallery();
        }
        else if (page <= 1)
        {
            if (page == 0) group = null;
            (page == 0 ? PlayFilter : TrendFilter).Reset(false);
            periods[page] = 0;
            Navigate(page == 0 ? HomeTab : GrowthTab,e);
        }
    }
    void PeriodChanged(object sender,RoutedEventArgs e)
    {
        if (!ready || switching || page > 1) return;
        periods[page] = int.Parse((string)((RadioButton)sender).Tag);
        FilterPage();
    }
    void FilterPage()
    {
        if (!ready) return;
        switch (page)
        {
            case 0: RefreshHistory(); break;
            case 1: RefreshTrend(); break;
            case 2: FillReviews(); break;
            case 3: RefreshGallery(); break;
            case 4: ShowStorage(); break;
        }
    }
    internal void Reload()
    {
        if (!ready || closing) return;
        int id = preferences.Profile;
        history = store.Recent(id).Select(r => new Row(r,catalog)).ToList();
        inbox = store.Recent(id,true).Select(r => new Row(r,catalog)).ToList();
        DisplayLedger();
    }
    // A server response changes one play. Keep the existing objects for the other
    // rows, especially in long histories and while a user is working in Review.
    void RefreshPlay(string id)
    {
        if (!ready || closing) return;
        var entry = store.Get(id);
        if (entry?.Play.Profile != preferences.Profile) return;
        if (inbox.Any(r => r.Play.Id == id)) inbox = inbox.Where(r => r.Play.Id != id).ToList();
        history.RemoveAll(r => r.Play.Id == id);
        if (entry.Status != States.Excluded)
        {
            var row = new Row(entry,catalog);
            var target = entry.Status == States.Review ? inbox = [..inbox] : history;
            int index = target.FindIndex(r => r.Play.At < row.Play.At ||
                r.Play.At == row.Play.At && string.CompareOrdinal(r.Play.Id,row.Play.Id) < 0);
            target.Insert(index < 0 ? target.Count : index,row);
        }
        DisplayLedger();
    }
    void DisplayLedger()
    {
        if (RetryPrompt.Visibility == Visibility.Visible) RefreshPrompt();
        ReviewCount.Text = inbox.Count > 0 ? inbox.Count.ToString() : "";
        ReviewTotal.Text = $"확인할 기록 {inbox.Count:N0}건";
        if (detail != null && Details.IsVisible && history.Find(r => r.Play.Id == detail.Play.Id) is { } row) ShowDetails(row);
        FilterPage();
    }
    static ScrollViewer? ScrollHost(DependencyObject parent)
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is ScrollViewer view) return view;
            if (ScrollHost(child) is { } nested) return nested;
        }
        return null;
    }
    static void ReplaceList<T>(ListBox list,List<T> items)
    {
        var view = ScrollHost(list);
        double offset = view?.VerticalOffset ?? 0;
        list.ItemsSource = items;
        if (offset > 0 && items.Count > 0) view?.ScrollToVerticalOffset(offset);
    }
    void HistoryViewportChanged(object sender,ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer view && view.ViewportWidth > 0)
            HistoryHeader.Padding = new Thickness(10,11,10 + Math.Max(0,HistoryList.ActualWidth-view.ViewportWidth),11);
    }
    void RefreshHistory()
    {
        if (!ready) return;
        var matches = (PlayFilter.Values with { Period = periods[0] }).Apply(history,DateTimeOffset.Now);
        if (group != null) matches = matches.Where(r => r.Play.MatchId == group);
        var items = (descending ? matches : matches.Reverse()).ToList();
        LeaveMatch.Visibility = ShowWhen(group != null);
        PlayCount.Text = items.Count.ToString("N0");
        if (HistoryList.ItemsSource is not List<Row> old || !old.SequenceEqual(items))
        {
            var selected = (HistoryList.SelectedItem as Row)?.Play.Id;
            ReplaceList(HistoryList,items);
            if (selected != null) HistoryList.SelectedItem = items.Find(r => r.Play.Id == selected);
        }
        NoHistory.Visibility = ShowWhen(items.Count == 0);
        ResetHistory.Visibility = ShowWhen(periods[0] != 0 || group != null || PlayFilter.Values != new Criteria());
        NoHistory.Text = history.Count == 0 ? "아직 이 PC에 저장된 플레이가 없습니다.\nVTrack을 켜 두고 DJMAX에서 한 곡을 플레이해 보세요." : "선택한 조건에 맞는 플레이가 없습니다.";
    }
    void SortHistory(object sender,RoutedEventArgs e)
    {
        descending = !descending;
        Order.Content = descending ? "최근 플레이  ↓" : "오래된 플레이  ↑";
        RefreshHistory();
    }
    void ClearMatch(object sender,RoutedEventArgs e) { group = null; RefreshHistory(); }
    void PickHistory(object sender,MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(HistoryList,o) is ListBoxItem { DataContext: Row r })
            ShowDetails(r);
    }
    void HistoryKey(object sender,KeyEventArgs e)
    {
        if (e.Key == Key.Enter && HistoryList.SelectedItem is Row r) ShowDetails(r);
    }
    internal void ShowDetails(Row r)
    {
        detail = r;
        var p = r.Play;
        DetailName.Text = r.Name; DetailName.ToolTip = r.Name;
        DetailAuthor.Text = $"{r.Author}    ·    {r.Dlc}";
        DetailTime.Text = $"{r.Date:yyyy.MM.dd  HH:mm:ss}    ·    {r.Mode}";
        DetailChart.Text = r.FullChart;
        DetailCover.Source = r.Jacket;
        DetailRate.Text = r.Rate + (p.Raw == null ? "" : $"     ·     {p.Raw:N0}점");
        DetailBest.Text = p.Prior == null ? "비교 기록 없음" : $"{(p.RemoteBasis ? "V-ARCHIVE" : "로컬")}    {Format.Rate(p.Prior)}     {r.Change}";
        DetailCombo.Text = r.Combo + (!p.Rewind && p.Breaks == 0 ? "     ·     BREAK 0" : "");
        DetailState.Text = r.Status;
        DetailNote.Text = string.Join("  ·  ",new[] { r.Note,p.Evidence }.Where(v => !string.IsNullOrWhiteSpace(v)));
        bool has = Pictures(p).Count > 0;
        DetailPictures.IsEnabled = has;
        DetailPictures.Content = has ? "캡처본 보기" : "원본 없음";
        GroupMatch.Visibility = ShowWhen(p.MatchId != null);
        Main.IsEnabled = false;
        if (!Details.IsVisible)
        {
            Details.Visibility = Visibility.Visible;
            Details.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }
    void ShadeClick(object sender,MouseButtonEventArgs e) { if (e.OriginalSource == Details) CloseDetails(sender,e); }
    void CloseDetails(object sender,RoutedEventArgs e)
    {
        Main.IsEnabled = true;
        Details.Visibility = Visibility.Collapsed;
        detail = null;
    }
    void DetailMatch(object sender,RoutedEventArgs e)
    {
        group = detail?.Play.MatchId;
        CloseDetails(sender,e);
        periods[0] = 0;
        PlayFilter.Reset(false);
        HomeTab.IsChecked = true;
        Navigate(HomeTab,e);
    }
    void DetailGrowth(object sender,RoutedEventArgs e)
    {
        var r = detail!;
        CloseDetails(sender,e);
        if (page != 1)
        {
            TrendFilter.Reset(false);
            periods[1] = 0;
        }
        trendKey = r.Key;
        trendPlay = r.Play.Id;
        GrowthTab.IsChecked = true;
        Navigate(GrowthTab,e);
    }
    void DetailCapture(object sender,RoutedEventArgs e)
    {
        if (detail != null) ShowViewer(Pictures(detail.Play),0);
    }

    async void ClosingWindow(object? sender,CancelEventArgs args)
    {
        if (closed) return;
        args.Cancel = true;
        if (closing) return;
        closing = true;
        ReleaseShortcut();
        hudTimer.Stop(); refreshTimer.Stop(); toastTimer.Stop();
        overlay.Close();
        lifetime.Cancel();
        if (sendingSelection != null) tasks.Add(sendingSelection);
        try { await Task.WhenAll(tasks.ToArray()); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        loop.Dispose(); api.Dispose(); store.Dispose();
        lifetime.Dispose();
        if (restartForUpdate)
        {
            try { updates!.Restart(); }
            catch (Exception)
            {
                MessageBox.Show("업데이트를 시작하지 못했습니다. VTrack을 다시 열고 설정에서 업데이트를 확인해 주세요.","VTrack");
            }
        }
        closed = true;
        _ = Dispatcher.BeginInvoke(Close);
    }
}
