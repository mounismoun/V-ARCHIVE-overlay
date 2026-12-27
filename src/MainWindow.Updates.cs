using System.Windows;
using VTrack.Capture;

namespace VTrack;

public partial class MainWindow
{
    readonly IAppUpdates? updates;
    bool checkingUpdate, downloadingUpdate, restartForUpdate;
    string? newVersion;

    void UpdateLater(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed;
    void CheckClicked(object sender, RoutedEventArgs e) => StartUpdateCheck(true);

    void StartUpdateCheck(bool manual)
    {
        if (closing || checkingUpdate || downloadingUpdate) return;
        if (updates?.Installed != true)
        {
            UpdateState.Text = "설치 프로그램으로 설치한 VTrack에서 업데이트할 수 있습니다.";
            CheckUpdate.IsEnabled = false;
            return;
        }
        tasks.Add(CheckVersion(manual,lifetime.Token));
    }

    async Task CheckVersion(bool manual, CancellationToken ct)
    {
        checkingUpdate = true;
        CheckUpdate.IsEnabled = false;
        UpdateBar.Visibility = Visibility.Collapsed;
        UpdateState.Text = "업데이트 확인 중…";
        try
        {
            newVersion = await Task.Run(() => updates!.Check(ct),ct);
            if (closing) return;
            UpdateState.Text = newVersion == null ? "최신 버전을 사용하고 있습니다." : $"새 버전 v{newVersion}이 있습니다.";
            if (newVersion != null)
            {
                UpdateMessage.Text = $"VTrack v{newVersion} 업데이트가 있습니다.";
                UpdateBar.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            newVersion = null;
            UpdateState.Text = "업데이트를 확인하지 못했습니다. 잠시 후 다시 시도해 주세요.";
            if (manual) Notify(UpdateState.Text);
        }
        finally
        {
            checkingUpdate = false;
            CheckUpdate.IsEnabled = true;
        }
    }

    bool GameBlocksUpdate()
    {
        if (test || Desktop.FindGame() == 0) return false;
        UpdateMessage.Text = "기록을 보호하기 위해 DJMAX를 종료한 뒤 업데이트해 주세요.";
        return true;
    }

    void InstallClicked(object sender, RoutedEventArgs e)
    {
        if (closing || checkingUpdate || downloadingUpdate || newVersion == null || GameBlocksUpdate()) return;
        tasks.Add(InstallVersion(lifetime.Token));
    }

    async Task InstallVersion(CancellationToken ct)
    {
        downloadingUpdate = true;
        CheckUpdate.IsEnabled = InstallUpdate.IsEnabled = Later.IsEnabled = false;
        UpdateMessage.Text = $"VTrack v{newVersion} 다운로드 준비 중…";
        var progress = new Progress<int>(n =>
        {
            if (downloadingUpdate && !closing)
                UpdateMessage.Text = $"VTrack v{newVersion} 다운로드 중  {Math.Clamp(n,0,100)}%";
        });
        try
        {
            await Task.Run(() => updates!.Download(progress,ct),ct);
            if (closing || GameBlocksUpdate()) return;
            UpdateMessage.Text = "업데이트를 적용하기 위해 VTrack을 다시 시작합니다.";
            restartForUpdate = true;
            // ClosingWindow drains OCR and sync, then hands off to Update.exe.
            _ = Dispatcher.BeginInvoke(Close);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            UpdateMessage.Text = "업데이트 파일을 받거나 확인하지 못했습니다. 다시 시도해 주세요.";
        }
        finally
        {
            downloadingUpdate = false;
            if (!restartForUpdate) CheckUpdate.IsEnabled = InstallUpdate.IsEnabled = Later.IsEnabled = true;
        }
    }
}
