using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VTrack.Ui;
using VTrack.Storage;
using VTrack.Capture;
namespace VTrack.Tests;

internal static partial class Program
{
    static void Render(FrameworkElement root, string folder, string file)
    {
        root.UpdateLayout();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var surface = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        surface.Render(root);
        var encode = new PngBitmapEncoder();
        encode.Frames.Add(BitmapFrame.Create(surface));
        using var stream = File.Create(Path.Combine(folder, file + ".png"));
        encode.Save(stream);
    }
    static void Open(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -18000; w.Top = -18000;
        w.ShowInTaskbar = w.ShowActivated = false;
        w.Show();
    }
    static void UI(string? file, string? jackets)
    {
        var folder = Path.GetFullPath(".test/ui-" + Guid.NewGuid().ToString("N"));
        var app = new App { TestHost = true }; app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Directory.CreateDirectory(folder);
        UpdateChecks(folder);
        using var s = new Store(folder);
        var db = s.Songs();
        if (jackets != null)
        {
            string target = Directory.CreateDirectory(Path.Combine(folder, "Jackets")).FullName;
            foreach (int id in new[] { 553, 81, 789, 218, 101 })
                File.Copy(Path.Combine(jackets, $"{id}.jpg"), Path.Combine(target, $"{id}.jpg"));
            s.Jackets.Load(db, null, null, default).GetAwaiter().GetResult();
        }
        var fake = new Fake();
        var w = new MainWindow(s,true,new Archive.Api(fake));
        Open(w);
        var root = (FrameworkElement)w.Content;
        w.ArchiveName.Text = "PlayerOne";
        Render(root,folder,"setup-light");
        w.FirstDark.IsChecked = true;
        Render(root,folder,"setup-dark");
        Check(s.Dark && w.ArchiveName.Text == "PlayerOne","theme change in setup");
        var login = w.LinkAccount("PlayerOne",(7,"fixture-key-not-real"));
        while (!login.IsCompleted) w.Dispatcher.Invoke(() => { },DispatcherPriority.ApplicationIdle);
        login.GetAwaiter().GetResult();
        Check(!w.Setup.IsVisible && w.Main.IsVisible && fake.Posts == 0,"successful onboarding without test post");
        Render(root,folder,"empty");
        var record = new Play { Profile=7, Name="DIE IN",Title=553,Button=6,Pattern="SC",Judge="NM",Rate=9938,Mc=true,Ended=true,Breaks=0,Trusted=true,Reason="검토 항목 예시" };
        Play Example(int title, int button, string pattern, int rate, int breaks, int minutes) => record with
        {
            Id = Guid.NewGuid().ToString("N"), Session = "ui", Title = title, Name = db.Get(title)!.Name,
            Button = button, Pattern = pattern, Rate = rate, Breaks = breaks, Mc = breaks == 0, At = record.At - minutes * 60000L
        };
        var samples = new[]
        {
            Example(553, 6, "SC", 9942, 1, 23), Example(81, 6, "HD", 9910, 1, 21),
            Example(789, 4, "SC", 9975, 0, 16), Example(218, 8, "SC", 9932, 1, 12) with { Judge = "HD", Round = 1, Side = 2 },
            Example(101, 6, "MX", 10000, 0, 9), Example(81, 6, "HD", 9908, 2, 6),
            Example(789, 4, "SC", 9981, 0, 3), Example(553, 6, "SC", 9957, 0, 0)
        };
        var all = samples.Concat(new[] { Example(553,6,"SC",9908,2,55),Example(553,6,"SC",9917,1,48),
            Example(553,6,"SC",9876,6,43),Example(553,6,"SC",9933,1,38) }).OrderBy(p=>p.At).ToArray();
        byte[]? bytes = file == null ? null : File.ReadAllBytes(file);
        for (int i = 0; i < all.Length; i++)
        {
            var p = all[i];
            s.Save(p,db,false,false);
            s.Finish(p.Id,i%3 == 0 ? States.Unchanged : States.Posted,"");
            if (bytes != null)
                s.Attach(p with { Picture = new([..bytes,(byte)i],p.At,"result") });
        }
        var review = record with { Name=db.Get(798)!.Name, Title=798, Pattern="MX", Rate=9998, Raw=999894, Trusted=false, Jacket=new(81,"Nightmare",false,true), Picture=bytes == null ? null : new(bytes,record.At,"result") };
        s.Save(review,db,true,false);
        s.Attach(review);
        w.Reload();
        Check(w.HistoryList.Items.Count == 12 && w.PlayCount.Text == "12","history count");
        w.SettingsTab.IsChecked = true;
        Check(w.CaptureMethod.SelectedIndex == 0,"default automatic capture");
        w.CaptureMethod.SelectedIndex = 1;
        Check(s.Settings.CaptureMode == CaptureMode.Client,"save client capture");
        w.CaptureMethod.SelectedIndex = 2;
        Check(s.Settings.CaptureMode == CaptureMode.Windows,"save Windows capture");
        w.CaptureMethod.SelectedIndex = 0;
        Check(w.ShortcutButton.Content.ToString()=="Insert","default selection shortcut");
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        Check(Desktop.RegisterSelection(hwnd,0,0x2D),"register Insert on desktop");
        Desktop.ReleaseSelection(hwnd);
        Console.WriteLine("PASS Insert registration");
        Click(w.ShortcutButton);
        w.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(w)!,0,System.Windows.Input.Key.F6)
            { RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        Check(s.Settings.SelectionKey == 0x75 && w.ShortcutButton.Content.ToString()=="F6","change shortcut");
        Click(w.ShortcutReset);
        Check(s.Settings.SelectionKey == 0x2D && w.ShortcutButton.Content.ToString()=="Insert","reset shortcut");
        w.PinSwitch.IsChecked = true; w.PinInput.Text = "PlayerOne";
        var apply = Find<Button>(w.PinBox).First();
        Click(apply);
        Check(s.Settings.GameNick == "PlayerOne" && w.PlayerName.Text == "PlayerOne","pin game nickname");
        w.LimitInput.Text = "500"; Click(w.ApplyStorage);
        Check(s.Settings.LimitMb == 500,"set capture limit");
        w.LimitInput.Text = "499"; Check(!w.ApplyStorage.IsEnabled,"reject small capacity");
        w.LimitInput.Text = "10001"; Check(!w.ApplyStorage.IsEnabled,"reject oversized capacity");
        w.LimitInput.Text = "10000"; Click(w.ApplyStorage);
        Check(s.Settings.LimitMb == 10000, "set upper limit through settings");
        w.LimitInput.Text = "2000"; Click(w.ApplyStorage);
        Check(w.RewindSwitch.IsChecked == true && s.Settings.SaveRewind,"rewind enabled by default");
        w.RewindSwitch.IsChecked = false; Check(!s.Settings.SaveRewind,"disable rewind");
        w.RewindSwitch.IsChecked = true; Check(s.Settings.SaveRewind,"enable rewind");
        w.OverlaySwitch.IsChecked = false; Check(!s.Settings.ShowOverlay,"turn overlay off");
        w.Toast.Visibility = Visibility.Collapsed;
        w.ShowNotice("V-ARCHIVE 갱신 완료","DIE IN   ·   6B SC   ·   99.57%");
        Check(w.NoticeBar.IsVisible && !w.NoticeAction.IsVisible,"shortcut status without overlay");
        w.Settings.ScrollToHome();
        Render(root,folder,"shortcut");
        w.ShowNotice("단축키 사용 불가","Insert 키가 이미 사용 중입니다. 설정에서 기록 전송 단축키를 변경해 주세요.");
        Check(Equals(w.NoticeAction.Content,"단축키 설정"),"shortcut conflict remedy");
        Render(root,folder,"key-action");
        Click(w.NoticeAction);
        w.ShowNotice("기록 전송 실패","게임 닉네임을 확인할 수 없습니다.");
        w.HomeTab.IsChecked = true;
        Render(root,folder,"nickname");
        Click(w.NoticeAction);
        Check(w.SettingsTab.IsChecked == true && !w.NoticeBar.IsVisible,"nickname shortcut");
        w.ShowNotice("화면 인식 확인 필요","게임 화면에 연결할 수 없습니다. 캡처 방식을 확인해 주세요.");
        Render(root,folder,"capture-action");
        Click(w.NoticeAction);
        w.ShowNotice("기록 전송 실패","인증 파일을 다시 선택해 주세요.");
        Check(Equals(w.NoticeAction.Content,"인증 파일 교체"),"auth remedy");
        Render(root,folder,"auth-action");
        Click(w.DismissNotice);
        Click(w.MakeBackup);
        Check(w.BackupState.Text.Contains("최근 백업") && w.BackupFolder.IsEnabled,"backup status");
        w.Toast.Visibility = Visibility.Collapsed;
        w.Settings.ScrollToEnd();
        w.UpdateState.Text = "최신 버전을 사용하고 있습니다.";
        var files = Enumerable.Range(0,800).Select(i => new CaptureItem(7,i.ToString(),"",i,"result",
            i < 80,i >= 60 && i < 160,[],1_000_000)).ToList();
        w.DisplayStorage(files);
        w.LimitInput.Text = "500";
        Check(w.ProtectedSize.Text.Contains("160 MB") && w.LimitPlan.Text.Contains("300장"),"protection overlap and cleanup preview");
        Render(root,folder,"storage");
        Click(w.CurrentNotes);
        Render(root,folder,"current-notes");
        Click(w.NotesClose);
        w.DisplayStorage(files.Select((f,i) => f with { Pinned = i < 550 }).ToList());
        Check(w.LimitPlan.Text.Contains("보호 용량"),"cannot delete protected captures");
        Render(root,folder,"protected");
        w.LimitInput.Text = "2000";
        w.OverlaySwitch.IsChecked = true; Check(s.Settings.ShowOverlay,"turn overlay on");
        w.Toast.Visibility = Visibility.Collapsed;
        foreach (var dark in new[] { true,false })
        {
            string tag = dark ? "-dark" : "-light";
            (dark ? w.Dark : w.Light).IsChecked = true;
            w.HomeTab.IsChecked = true; Render(root,folder,"history"+tag);
            Check(w.ResultTip.IsVisible && w.ResultTip.Inlines.OfType<System.Windows.Documents.Run>()
                .Any(run => run.Text.Contains(Recognition.ReviewIssues.EnterTip)),"home and overlay share the same advice");
            w.PlayFilter.Query.Text = "DIE IN";
            Check(w.PlayCount.Text == "6","history search");
            w.PlayFilter.ButtonBox.SelectedIndex = 1;
            Check(w.PlayCount.Text == "0","search AND button filter");
            Check(!w.PlayFilter.Status.Items.Contains(States.Review) && !w.TrendFilter.Status.Items.Contains(States.Review)
                && w.ImageFilter.Status.Items.Contains(States.Review),"review filter only in captures");
            w.PlayFilter.Level.SelectedIndex = 12;
            w.PlayFilter.Status.SelectedIndex = 1;
            Check(w.PlayFilter.ActiveCount.Text.Trim() == "2" && w.ResetHistory.IsVisible,"active filters");
            Render(root,folder,"filter"+tag);
            Click(w.ResetHistory);
            Check(w.PlayCount.Text == "12","clear empty history");
            var first = (Row)w.HistoryList.Items[0];
            w.HistoryList.SelectedItem = first;
            w.ShowDetails(first);
            Render(root,folder,"detail"+tag);
            var surface = (Border)w.HistoryList.Template.FindName("ListSurface",w.HistoryList);
            Check(!w.HistoryList.IsEnabled && surface.Background == w.HistoryList.FindResource("Bg") &&
                Find<ScrollViewer>(w.HistoryList).First().CanContentScroll,"disabled list retains theme and scrolling "+tag);
            var chart = Find<Button>(w.Details).First(b => Equals(b.Content,"성장 추이 보기"));
            Click(chart);
            Render(root,folder,"growth"+tag);
            Check(w.Chart.Count == 6,"chart points");
            w.Chart.Choose(1); Check(w.PointNumber.Text == "2회차","selected point");
            w.TrendFilter.Query.Text = "Ventilator";
            Check(w.Chart.Count == 1,"one-play chart");
            w.TrendFilter.Query.Text = "Magnolia";
            Check(w.Chart.Count == 0,"empty chart");
            w.TrendFilter.Mode.SelectedIndex = 1;
            Click(w.TrendFilter.Extra);
            Render(root,folder,"trend-empty"+tag);
            Click(w.ResetTrend);
            Click(w.TrendFilter.Extra);
            Check(w.Chart.Count > 0,"clear empty trend");
            w.ReviewTab.IsChecked = true; w.Choices.SelectedIndex = 0;
            Check(w.ReviewActions.IsVisible && w.RetryAll.IsEnabled == (bytes != null),"batch action in review");
            Render(root,folder,"review"+tag);
            w.GalleryTab.IsChecked = true;
            if (bytes != null)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                int Ready() => Find<Image>(w.CaptureGrid).Count(i => i.Name == "Preview" && i.Source != null);
                while (Ready() < 6 && timer.ElapsedMilliseconds < 3000)
                    w.Dispatcher.Invoke(() => { },DispatcherPriority.ApplicationIdle);
                Check(Ready() >= 6,"thumbnails loaded");
            }
            Render(root,folder,"gallery"+tag);
            w.ImageFilter.Query.Text = "Magnolia";
            w.ImageFilter.Status.SelectedItem = States.Review;
            Click(w.ImageFilter.Extra);
            Render(root,folder,"gallery-empty"+tag);
            Click(w.ResetCaptures);
            Click(w.ImageFilter.Extra);
            Check(w.ImageFilter.Values == new Criteria(),"clear empty gallery");
            if (bytes != null)
            {
                w.ImageFilter.Query.Text = "Nightmare";
                Check(w.ImageCount.Text == "캡처 2장", "gallery filter uses linked plays");
                w.CaptureGrid.UpdateLayout();
                var firstPhoto = Find<Button>(w.CaptureGrid).First(b => b.ContextMenu != null);
                Click(firstPhoto);
                Check(w.Viewer.IsVisible && w.Large.Source != null,"open gallery image");
                Click(w.Actual);
                Check(w.Large.Stretch == Stretch.None,"zoom to full image");
                Click(w.Keep);
                Check(!w.Remove.IsEnabled, "pinned image cannot be deleted");
                Click(w.Keep);
                Click(Find<Button>(w.Viewer).First(b => Equals(b.Content,"×")));
                Check(!w.Viewer.IsVisible && w.Main.IsEnabled,"return from gallery image");
                w.ImageFilter.Reset();
            }
            w.SettingsTab.IsChecked = true;
            Render(root,folder,"settings"+tag);
        }
        w.PinSwitch.IsChecked = false;
        Check(s.Settings.ReadProfile && w.PlayerName.Text == "닉네임 미확인","reconfirm after unpinning");
        w.Width = 960; w.Height = 600;
        w.HomeTab.IsChecked = true;
        Render(root,folder,"compact");
        w.ReviewTab.IsChecked = true;
        Check(w.ConfirmLocal.IsEnabled,"review selection");
        Click(w.ConfirmLocal);
        Check(s.Counts(7) == (13,0,0) && fake.Posts == 0,"review correction remains local");
        Check(!w.RetryAll.IsEnabled,"empty review disables batch");
        var incomplete = Example(553,6,"SC",9998,0,0) with
        {
            Trusted=false, Mc=null, StableReadings=1, Reason="원본 재판독 · 곡과 채보를 확인해 주세요."
        };
        s.Save(incomplete,db,true,false);
        w.Reload();
        Check(w.ReviewReason.Text.Contains("MAX COMBO") && w.ReviewReason.Text.Contains("1/3")
            && !w.ConfirmLocal.IsEnabled, "legacy incomplete capture explains missing MC and readings");
        Check(!w.CorrectionFields.IsVisible && !w.ConfirmLocal.IsVisible && !w.RetryScan.IsEnabled &&
            !w.RetryAll.IsEnabled,"locked correction without original");
        w.Toast.Visibility = Visibility.Collapsed;
        Render(root,folder,"missing");
        var retry = w.Dispatcher.InvokeAsync(async () =>
        {
            var work = w.RunReviewBatch([incomplete.Id]);
            Check(!w.ReviewEdits.IsEnabled && Equals(w.RetryAll.Content,"중지"),"review edits locked while running");
            await work;
        }).Task.Unwrap();
        while (!retry.IsCompleted) w.Dispatcher.Invoke(() => { },DispatcherPriority.ApplicationIdle);
        retry.GetAwaiter().GetResult();
        Check(w.ReviewEdits.IsEnabled && w.BatchStatus.Text.Contains("건너뜀 1건") &&
            s.Counts(7)==(13,1,0) && fake.Posts==0,"missing original stays in review");
        Render(root,folder,"batch-complete");
        var overlay = new Overlay { Jackets = s.Jackets };
        var loading = db.Get(673)!;
        w.ShowTrack(loading);
        Check(w.SelectedTrack.IsVisible && w.TrackName.Text.Contains(loading.Name), "live selection in app");
        w.ShowTrack(null);
        overlay.PopulateLoading(loading);
        Open(overlay);
        Check(overlay.Scores.Visibility == Visibility.Collapsed && overlay.Song.Text == loading.Name, "loading overlay has no scores");
        foreach (bool checking in new[]{false,true})
        {
            var progress = new ResultProgress(7,new ResultView(Recognition.Screen.Freestyle),100,checking);
            overlay.PopulateMessage(progress.Title,progress.Body);
            overlay.Height = overlay.Card.Height;
            Render((FrameworkElement)overlay.Content,folder,checking ? "checking" : "reading");
            Check(overlay.MessagePanel.IsVisible && overlay.MessageBody.ActualHeight <= 42,"reading HUD fits");
        }
        overlay.PopulateMessage("선곡 기록 전송 실패","현재 960×540에서는 선곡 기록의 작은 숫자를 검증할 수 없습니다. 1280×720 이상으로 변경해 주세요.");
        Check(overlay.MessagePanel.IsVisible && !overlay.RecordPanel.IsVisible,"diagnostic HUD");
        overlay.Height = overlay.Card.Height;
        Render((FrameworkElement)overlay.Content,folder,"diagnostic");
        overlay.PopulateMessage("기록 인식 실패 · 검토함",Recognition.ReviewIssues.Explain(
            incomplete with { Reason="레벨 확인 필요", ShortResult=true }));
        overlay.Height = overlay.Card.Height;
        Render((FrameworkElement)overlay.Content,folder,"early-exit");
        Check(overlay.MessageBody.Text.Contains("Enter") && overlay.MessageBody.ActualHeight < 126,
            "early exit advice fits HUD");
        overlay.Height = 184;
        overlay.Populate(s.Get(samples[^1].Id)!,"PlayerOne");
        Check(overlay.Scores.Visibility == Visibility.Visible && overlay.Card.Height == 184, "return to result HUD");
        Render((FrameworkElement)overlay.Content,folder,"overlay");
        overlay.Close(); w.Close();
        w.Dispatcher.Invoke(() => { },DispatcherPriority.ApplicationIdle);
        if (bytes != null)
        {
            using var old = new Store(folder);
            old.Dark = true;
            old.Settings = new Preferences { UserNo=9, GameNick="PlayerOne" };
            old.RecordVersion(9,"0.4.14");
            var item = incomplete with { Id=Guid.NewGuid().ToString("N"), Profile=9, Picture=new(bytes,record.At,"result"),
                Name=db.Get(798)!.Name, Title=798, Button=6, Pattern="MX", Rate=9998, Raw=999894, Reason="리절트 연출 완료를 확인하지 못했습니다." };
            old.Save(item,db,true,false);
            old.Attach(item);
            var upgraded = new MainWindow(old,true,new Archive.Api(fake));
            Open(upgraded);
            Check(!old.RecordVersion(9,AppUpdates.Version),"upgrade recorded");
            Check(upgraded.RetryPrompt.IsVisible && upgraded.RetryMessage.Text.Contains("미확인 기록이 1건") &&
                upgraded.RetryMessage.Text.Contains("인식 기능이 개선된 경우"),"conditional prompt on recognition update");
            Render((FrameworkElement)upgraded.Content,folder,"retry-home");
            Click(upgraded.DismissRetry);
            upgraded.CheckReviewPrompt(AppUpdates.Version,AppUpdates.RecognitionRelease);
            Check(!upgraded.RetryPrompt.IsVisible,"no repeated prompt");
            upgraded.CheckReviewPrompt("1.0.1","1.0.0");
            Check(!upgraded.RetryPrompt.IsVisible,"older recognition marker does not trigger on later UX release");
            upgraded.ShowNotice("기록 인식 실패 · 검토함",Recognition.ReviewIssues.Explain(item with {ShortResult=true}),play:item);
            Check(Equals(upgraded.NoticeAction.Content,"검토함 열기"),"early exit remedy");
            Render((FrameworkElement)upgraded.Content,folder,"early-action");
            Click(upgraded.NoticeAction);
            Check(upgraded.ReviewTab.IsChecked == true && !upgraded.NoticeBar.IsVisible,"review opened");
            Check(!upgraded.CorrectionFields.IsVisible && upgraded.RetryScan.IsEnabled,"retry without correction");
            Render((FrameworkElement)upgraded.Content,folder,"review-prompt");
            Check(!upgraded.RetryPrompt.IsVisible && fake.Posts==0,"no automatic batch");
            upgraded.Close();
            w.Dispatcher.Invoke(() => { },DispatcherPriority.ApplicationIdle);
        }
        Console.WriteLine("PASS UI " + folder);
    }
    static IEnumerable<T> Find<T>(DependencyObject parent) where T:FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T t) yield return t;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }
    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
