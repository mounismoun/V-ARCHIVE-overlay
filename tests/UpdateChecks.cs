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
            progress.Report(50);
            if (Offline) throw new IOException();
            return Task.CompletedTask;
        }
        public void Restart() => Restarts++;
    }

    static void UpdateChecks()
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
            var updater = new TestUpdates();
            bool running = true;
            // Simulate DJMAX starting during the first download and staying open through manual retries.
            var w = new MainWindow(data,true,new Archive.Api(new Fake()),updater,() => running || updater.Downloads > 0);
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
            Check(updater.Checks == 1 && updater.Downloads == 0 && w.UpdateMessage.Text.Contains("1.2.3"),
                "startup checks once without downloading");
            Press(w.InstallUpdate);
            Check(updater.Downloads == 0 && w.UpdateMessage.Text.Contains("업데이트 확인"),
                "startup offer directs active game to manual check");
            running = false;
            Press(w.InstallUpdate);
            Wait(() => w.InstallUpdate.IsEnabled);
            Check(updater.Downloads == 1 && updater.Restarts == 0 && w.UpdateMessage.Text.Contains("업데이트 확인"),
                "startup offer defers restart if game opens during download");
            Press(w.Later);
            w.SettingsTab.IsChecked = true;
            Check(!w.UpdateBar.IsVisible && w.AppVersion.Text.Contains(AppUpdates.Version),"defer and show version");
            updater.Offline = true;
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
            Check(w.UpdateMessage.Text.Contains("기록 인식") && updater.Downloads == 1,
                "manual check warns about recognition pause and waits for consent");
            updater.Offline = true;
            Press(w.InstallUpdate);
            Wait(() => w.InstallUpdate.IsEnabled);
            Check(updater.Restarts == 0 && w.UpdateMessage.Text.Contains("다시 시도"),"failed download stays open");
            updater.Offline = false;
            Press(w.InstallUpdate);
            Wait(() => !w.IsVisible);
            Check(updater.Downloads == 3 && updater.Restarts == 1,"manual retry restarts once with DJMAX running");
            using var reopened = new Store(folder);
            Check(reopened.Settings.GameNick == "PLAYER","preserve settings");
        }
        finally { Clean(folder); }
    }
}
