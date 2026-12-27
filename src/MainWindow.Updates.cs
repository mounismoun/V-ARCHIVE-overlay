using System.Windows;

namespace VTrack;

public partial class MainWindow
{
    readonly IAppUpdates? updates;
    readonly Func<bool> gameRunning;
    bool checkingUpdate, downloadingUpdate, restartForUpdate;
    sealed record UpdateOffer(string Version);
    UpdateOffer? offer;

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
        offer = null;
        CheckUpdate.IsEnabled = false;
        UpdateBar.Visibility = Visibility.Collapsed;
        UpdateState.Text = "업데이트 확인 중…";
        try
        {
            var newVersion = await Task.Run(() => updates!.Check(ct),ct);
            if (closing) return;
            UpdateState.Text = newVersion == null ? "최신 버전을 사용하고 있습니다." : $"새 버전 v{newVersion}이 있습니다.";
            if (newVersion != null)
            {
                offer = new(newVersion);
                UpdateMessage.Text = $"VTrack v{newVersion} 업데이트가 있습니다.\n" +
                    (gameRunning() ? "DJMAX는 계속 실행됩니다. " : "") + "VTrack 재시작 중에는 기록 인식이 잠시 중단됩니다.";
                UpdateBar.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            UpdateState.Text = "업데이트를 확인하지 못했습니다. 잠시 후 다시 시도해 주세요.";
            if (manual) Notify(UpdateState.Text);
        }
        finally
        {
            checkingUpdate = false;
            CheckUpdate.IsEnabled = true;
        }
    }

    internal const string Changes0415 = """
        • DJMAX 실행 중에도 메인 화면에서 바로 업데이트할 수 있습니다.
        • 앱에서 버전별 변경 사항을 확인할 수 있습니다.
        • 인식 기능이 개선된 버전에서만 검토함 재판독을 안내합니다.
        • 검토함에서 불필요한 입력란을 숨기고 실패 원인에 맞는 작업을 표시합니다.
        • 목록에서 상세 필터 수를 확인하고 빈 결과에서 필터를 초기화할 수 있습니다.
        • 오버레이를 꺼도 기록 전송 단축키와 앱 알림을 사용할 수 있습니다.
        • 캡처 정리 예상량과 최근 백업 시각을 보여주고 백업 폴더를 바로 엽니다.
        • 첫 실행 화면에서 자동 전송 범위를 안내합니다.
        """;
    System.Windows.Controls.Button? notesSource;
    int notesRequest;
    async void ShowNotes(object sender,RoutedEventArgs e)
    {
        notesSource = sender as System.Windows.Controls.Button;
        string version = sender == OfferNotes ? offer?.Version ?? AppUpdates.Version : AppUpdates.Version;
        int request = ++notesRequest;
        NotesTitle.Text = $"v{version} 변경 사항";
        NotesBody.Text = "변경 사항을 불러오고 있습니다…";
        NotesScroll.ScrollToTop();
        NotesPanel.Visibility = Visibility.Visible;
        Main.IsHitTestVisible = false;
        NotesClose.Focus();
        string? notes = null;
        try
        {
            if (updates != null) notes = await updates.Notes(version,lifetime.Token);
        }
        catch (Exception) { /* Notes are optional and must never block the update. */ }
        if (closing || request != notesRequest) return;
        NotesBody.Text = !string.IsNullOrWhiteSpace(notes) ? notes :
            version == "0.4.15" ? Changes0415 : "변경 사항을 불러오지 못했습니다. 잠시 후 다시 시도해 주세요.";
    }
    void HideNotes(object sender,RoutedEventArgs e)
    {
        notesRequest++;
        NotesPanel.Visibility = Visibility.Collapsed;
        Main.IsHitTestVisible = true;
        notesSource?.Focus();
    }

    void InstallClicked(object sender, RoutedEventArgs e)
    {
        if (closing || checkingUpdate || downloadingUpdate || restartForUpdate || offer == null) return;
        tasks.Add(InstallVersion(offer,lifetime.Token));
    }

    async Task InstallVersion(UpdateOffer update, CancellationToken ct)
    {
        downloadingUpdate = true;
        OfferNotes.IsEnabled = CheckUpdate.IsEnabled = InstallUpdate.IsEnabled = Later.IsEnabled = false;
        UpdateMessage.Text = $"VTrack v{update.Version} 다운로드 준비 중…";
        var progress = new Progress<int>(n =>
        {
            if (downloadingUpdate && !closing && !restartForUpdate)
                UpdateMessage.Text = $"VTrack v{update.Version} 다운로드 중  {Math.Clamp(n,0,100)}%";
        });
        try
        {
            await Task.Run(() => updates!.Download(progress,ct),ct);
            if (closing) return;
            UpdateMessage.Text = "업데이트를 적용하기 위해 VTrack을 다시 시작합니다.";
            restartForUpdate = true;
            // ClosingWindow drains OCR and sync, then hands off to Update.exe.
            _ = Dispatcher.BeginInvoke(Close);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            UpdateMessage.Text = "업데이트 파일을 받거나 확인하지 못했습니다. 다시 시도해 주세요.\nVTrack 재시작 중에는 기록 인식이 잠시 중단됩니다.";
        }
        finally
        {
            downloadingUpdate = false;
            if (!restartForUpdate) OfferNotes.IsEnabled = CheckUpdate.IsEnabled = InstallUpdate.IsEnabled = Later.IsEnabled = true;
        }
    }
}
