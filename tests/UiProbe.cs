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
        UpdateChecks();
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
        w.ArchiveName.Text = "fixture";
        Render(root,folder,"setup-light");
        w.FirstDark.IsChecked = true;
        Render(root,folder,"setup-dark");
        Check(s.Dark && w.ArchiveName.Text == "fixture","theme change in setup");
        var login = w.LinkAccount("fixture",(7,"fixture-key-not-real"));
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
        var review = record with { Trusted=false, Jacket=new(81,"Nightmare",false,true), Picture=bytes == null ? null : new(bytes,record.At,"result") };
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
        w.OverlaySwitch.IsChecked = false; Check(!s.Settings.ShowOverlay,"turn overlay off");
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
            w.PlayFilter.Reset();
            var first = (Row)w.HistoryList.Items[0];
            w.ShowDetails(first);
            Render(root,folder,"detail"+tag);
            var chart = Find<Button>(w.Details).First(b => Equals(b.Content,"성장 추이 보기"));
            Click(chart);
            Render(root,folder,"growth"+tag);
            Check(w.Chart.Count == 6,"chart points");
            w.Chart.Choose(1); Check(w.PointNumber.Text == "2회차","selected point");
            w.TrendFilter.Query.Text = "Ventilator";
            Check(w.Chart.Count == 1,"one-play chart");
            w.TrendFilter.Query.Text = "no match here";
            Check(w.Chart.Count == 0,"empty chart");
            w.TrendFilter.Reset();
            w.ReviewTab.IsChecked = true; w.Choices.SelectedIndex = 0;
            Check(w.ReviewActions.IsVisible && w.RetryAll.IsEnabled,"batch action in review");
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
