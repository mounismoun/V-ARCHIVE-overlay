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
        using var s = new Store(folder);
        var db = s.Songs();
        if (jackets != null)
        {
            string target = Directory.CreateDirectory(Path.Combine(folder, "Jackets")).FullName;
            foreach (int id in new[] { 553, 81, 789, 218, 101 })
                File.Copy(Path.Combine(jackets, $"{id}.jpg"), Path.Combine(target, $"{id}.jpg"));
            s.Jackets.Load(db, null, null, default).GetAwaiter().GetResult();
        }
        var w = new MainWindow(s, true);
        Open(w); var root = (FrameworkElement)w.Content;
        Render(root, folder, "home");
        var record = new Play { Name = "DIE IN", Title = 553, Button = 6, Pattern = "SC", Judge = "NM", Rate = 9938, Mc = true, Ended = true, Breaks = 0, Reason = "검토 항목 예시" };
        Play Example(int title, int button, string pattern, int rate, int breaks, int minutes) => record with
        {
            Id = Guid.NewGuid().ToString("N"), Session = w.SessionId, Title = title, Name = db.Get(title)!.Name,
            Button = button, Pattern = pattern, Rate = rate, Breaks = breaks, Mc = breaks == 0, At = record.At - minutes * 60000L
        };
        var samples = new[]
        {
            Example(553, 6, "SC", 9942, 1, 23), Example(81, 6, "HD", 9910, 1, 21),
            Example(789, 4, "SC", 9975, 0, 16), Example(218, 8, "SC", 9932, 1, 12) with { Judge = "HD", Round = 1, Side = 2 },
            Example(101, 6, "MX", 10000, 0, 9), Example(81, 6, "HD", 9908, 2, 6),
            Example(789, 4, "SC", 9981, 0, 3), Example(553, 6, "SC", 9957, 0, 0)
        };
        foreach (var p in samples) s.Save(p, db, false, false);
        s.Save(record, db, true, false);
        w.ReviewTab.IsChecked = true;
        Render(root, folder, "review");
        w.HomeTab.IsChecked = true;
        Render(root, folder, "history");
        if (jackets != null) Check(w.HeroJacket.Source != null && ((Row)w.PlayList.Items[0]).Jacket != null, "history jackets");
        w.Search.Text = "NO RESULTS";
        Check(w.PlayList.Items.Count == 0, "search");
        w.Search.Clear();
        w.OptionsTab.IsChecked = true;
        Render(root, folder, "settings");
        foreach (var button in new[] { w.B4, w.B5, w.B8, w.B6 })
        {
            button.IsChecked = false;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Check(w.B6.IsChecked == true && s.Settings.Buttons.SequenceEqual(new[] { 6 }), "sync filters apply immediately and keep at least one button");
        w.ScanTab.IsChecked = true;
        Check(w.DetectNick.IsChecked == true && w.GameNick.IsReadOnly, "detect name initially");
        w.AcceptProfileName("Player1");
        Check(w.GameNick.Text == "Player1" && s.Settings is { GameNick: "Player1", ReadProfile: true }, "persist detected identity");
        Render(root, folder, "scan");
        w.DetectNick.IsChecked = false;
        w.DetectNick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        w.AcceptProfileName("Other");
        Check(!w.GameNick.IsReadOnly && s.Settings.GameNick == "Player1" && !s.Settings.ReadProfile, "manual override wins");
        var edit = new RecordWindow(db, s, s.Settings, "ui", s.Get(record.Id));
        edit.WindowStartupLocation = WindowStartupLocation.Manual; edit.Left = -14000; edit.Top = -14000;
        edit.Dispatcher.BeginInvoke(new Action(() =>
        {
            Render((FrameworkElement)edit.Content, folder, "edit");
            edit.Rate.Text = "100.05";
            Check(!edit.Save.IsEnabled, "invalid rate blocks review");
            edit.Rate.Text = "99.38";
            Check(edit.Save.IsEnabled, "valid review form");
            edit.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        Check(edit.ShowDialog() == true, "review accepted");
        if (jackets != null)
        {
            var mismatch = record with { Id = "disputed", Jacket = new JacketHit(81, "Nightmare", false, true) };
            var pending = s.Save(mismatch, db, true, false);
            var compare = new RecordWindow(db, s, s.Settings, "ui", pending);
            Open(compare);
            Check(compare.UseJacket.IsVisible && compare.AlternateJacket.Source != null, "alternate shown");
            compare.UseJacket.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(compare.SongList.SelectedItem is Song { Title: 81 } && compare.DetailJacket.Source == s.Jackets.Image(81), "choose jacket candidate");
            compare.Close();
        }
        Check(s.Get(record.Id)?.Status == States.Local && s.Counts(0).Pending == 0, "manual review stays local");
        var details = new RecordWindow(db, s, s.Settings, "ui", s.Recent(0)[0]);
        Open(details);
        Render((FrameworkElement)details.Content, folder, "details");
        details.Close();
        if (file != null)
        {
            using var loop = new MonitorLoop(() => db, () => new Preferences(), _ => { }, _ => { });
            var f = loop.Inspect(file);
            Check(f.Scan?.Result != null && f.Preview != null, "file read");
            w.Preview.Source = f.Preview; w.NoPreview.Visibility = Visibility.Collapsed;
            w.ScanDetail.Text = f.Scan?.Detail;
            Render(root, folder, "preview");
            var p = f.Scan?.Result!;
            if (p is { Battle: true })
            {
                var candidate = s.Save(p!, db, true, false)!;
                var verify = new RecordWindow(db, s, s.Settings, "ui", candidate) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -13000, Top = -13000 };
                verify.Dispatcher.BeginInvoke(new Action(() =>
                {
                    verify.Side.SelectedIndex = 1;
                    Check(verify.Rate.Text == "99.98" && verify.Breaks.Text == "0", "left column");
                    verify.Side.SelectedIndex = 2;
                    Check(verify.Rate.Text == "99.32" && verify.Breaks.Text == "1", "right column");
                    Check(!verify.Save.IsEnabled, "verify match end");
                    verify.EndCheck.IsChecked = true;
                    verify.EndCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(verify.Save.IsEnabled, "ready to review selected side");
                    verify.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
                Check(verify.ShowDialog() == true, "save selected");
                var local = s.Get(p.Id)!.Play;
                Check(local.Side == 2 && local.Judge == "HD" && local.Rate == 9932 && local.Mc == false && local.Right == null, "no opponent persisted after confirmation");
            }
        }
        var hud = new Overlay { Jackets = s.Jackets };
        var history = s.Recent(0, session: w.SessionId);
        hud.Populate(history[0] with { Status = States.Posted });
        Open(hud);
        Render((FrameworkElement)hud.Content, folder, "hud");
        if (jackets != null) Check(hud.Cover.Source != null, "HUD jacket");
        hud.Populate(history[0] with { Status = States.Review, Note = "본인 열과 최종 기록 확인" });
        Render((FrameworkElement)hud.Content, folder, "hud-review");
        hud.Populate(null, "인식 실패");
        Render((FrameworkElement)hud.Content, folder, "hud-fail"); hud.Close();
        w.HomeTab.IsChecked = true; w.Width = 940; w.Height = 590;
        Render(root, folder, "small");
        w.Close(); app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Console.WriteLine(folder);
        Console.WriteLine("PASS UI");
    }
}
