using System.Windows.Threading;
using Velopack;
using VTrack.Storage;

namespace VTrack.Tests;

internal static partial class Program
{
    sealed class TestUpdates : IAppUpdates
    {
        public bool Installed => true;
        public int Checks, Downloads, Restarts;
        public bool Offline;
        public int NoteRequests;
        public Action? DownloadStarted;
        public Task<string?> Notes(string version,CancellationToken ct)
        {
            NoteRequests++;
            if (Offline) throw new HttpRequestException();
            return Task.FromResult<string?>(MainWindow.Changes0416);
        }
        public string? Target = "1.2.3";
        public Task<string?> Check(CancellationToken ct)
        {
            Checks++;
            if (Offline) throw new HttpRequestException();
            return Task.FromResult(Target);
        }
        public Task Download(IProgress<int> progress,CancellationToken ct)
        {
            Downloads++;
            DownloadStarted?.Invoke();
            progress.Report(50);
            if (Offline) throw new IOException();
            return Task.CompletedTask;
        }
        public void Restart() => Restarts++;
    }

    static void UpdateChecks(string images)
    {
        var current = SemanticVersion.Parse("0.4.9");
        bool Accept(string version, string id="VTrack.App", string? name=null)
        {
            return AppUpdates.Allowed(new VelopackAsset {
                PackageId=id, Version=SemanticVersion.Parse(version), Type=VelopackAssetType.Full,
                FileName=name ?? $"VTrack.App-{version}-full.nupkg", Size=42, SHA256=new string('A',64)
            },current);
        }
        Check(Accept("0.4.10") && !Accept("0.4.9") && !Accept("0.4.7") && !Accept("1.0.0-beta.2"),
            "newer stable releases only");
        Check(!Accept("0.5.0","Other") && !Accept("0.5.0",name:"../bad.nupkg"),"fixed package and asset name");
        var folder = Scratch();
        try
        {
            using var data = new Store(folder);
            data.Settings = new Preferences { UserNo = 7, GameNick = "PLAYER" };
            data.Dark = true;
            var updater = new TestUpdates { Target = "0.4.16" };
            bool running = true;
            var w = new MainWindow(data,true,new Archive.Api(new Fake()),updater,() => running);
            void Press(System.Windows.Controls.Button b) =>
                w.Dispatcher.Invoke(() => Click(b),DispatcherPriority.Input);
            void Wait(Func<bool> done)
            {
                long stop = Environment.TickCount64 + 8000;
                while (!done() && Environment.TickCount64 < stop)
                    w.Dispatcher.Invoke(() => { },DispatcherPriority.ApplicationIdle);
                Check(done(),"update action finished");
            }
            Open(w);
            Wait(() => w.UpdateBar.IsVisible);
            Check(updater.Checks == 1 && updater.Downloads == 0 && updater.NoteRequests == 0 && w.UpdateMessage.Text.Contains("기록 인식"),
                "startup checks once without downloading");
            Render((System.Windows.FrameworkElement)w.Content,images,"offer");
            Press(w.OfferNotes);
            Check(w.NotesPanel.IsVisible && w.NotesBody.Text.Contains("하단 키") && updater.Downloads == 0,"preview only");
            Render((System.Windows.FrameworkElement)w.Content,images,"release-notes");
            Press(w.NotesClose);
            Press(w.InstallUpdate);
            Wait(() => !w.IsVisible);
            Check(updater.Downloads == 1 && updater.Restarts == 1,"main button while game is active");
            using var next = new Store(folder);
            updater = new TestUpdates();
            w = new MainWindow(next,true,new Archive.Api(new Fake()),updater,() => running);
            Open(w);
            Wait(() => w.UpdateBar.IsVisible);
            Press(w.Later);
            w.SettingsTab.IsChecked = true;
            Check(!w.UpdateBar.IsVisible && w.AppVersion.Text.Contains(AppUpdates.Version),"defer and show version");
            updater.Offline = true;
            Press(w.CurrentNotes);
            Check(w.NotesBody.Text.Contains("DataErr0r"),"offline notes for installed build");
            Press(w.NotesClose);
            Press(w.CheckUpdate);
            Wait(() => w.CheckUpdate.IsEnabled);
            Check(!w.UpdateBar.IsVisible && w.UpdateState.Text.Contains("못했습니다"),"offline check");
            updater.Offline = false;
            updater.Target = null;
            Press(w.CheckUpdate);
            Wait(() => w.CheckUpdate.IsEnabled);
            Check(!w.UpdateBar.IsVisible && w.UpdateState.Text.Contains("최신"),"no new release");
            updater.Target = "1.2.3";
            Press(w.CheckUpdate);
            Wait(() => w.UpdateBar.IsVisible);
            Check(w.UpdateMessage.Text.Contains("기록 인식") && updater.Downloads == 0,
                "manual check warns about recognition pause and waits for consent");
            updater.Offline = true;
            Press(w.OfferNotes);
            Check(w.NotesBody.Text.Contains("못했습니다"),"missing notes never block update");
            Press(w.NotesClose);
            Press(w.InstallUpdate);
            Wait(() => w.InstallUpdate.IsEnabled);
            Check(updater.Restarts == 0 && w.UpdateMessage.Text.Contains("다시 시도"),"failed download stays open");
            updater.Offline = false;
            running = false;
            updater.DownloadStarted = () => running = true;
            Press(w.InstallUpdate);
            Wait(() => !w.IsVisible);
            Check(running && updater.Downloads == 2 && updater.Restarts == 1,"manual retry restarts once with DJMAX running");
            using var reopened = new Store(folder);
            Check(reopened.Settings.GameNick == "PLAYER","preserve settings");
        }
        finally { Clean(folder); }
    }
}
