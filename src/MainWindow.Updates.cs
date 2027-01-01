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

    internal const string Changes0419 = """
        • DataErr0r처럼 숫자와 영문자가 비슷하게 보이는 곡명을 재킷과 함께 확인합니다.
        • 한글 곡명과 반복되는 특수문자의 인식을 개선했습니다.
        """;
    internal const string Changes0418 = """
        • 래더와 VS 매치에서 점수판이 잠시 사라져도 플레이 중인 기록이 검토함에 남지 않도록 수정했습니다.
        • 특수문자와 한자가 포함된 곡을 재킷과 곡 정보로 더 정확하게 인식합니다.
        • 화면 전환과 판독 결과를 확인할 수 있는 진단 로그를 PC에 남깁니다.
        • 래더와 VS 매치에서 점수판에 잘려 보이는 긴 곡명을 재킷과 최종 결과표로 확인합니다.
        • 곡명 별칭을 지원해 Cata (feat. 앤씨아)를 Cata (feat. NC.A)로 인식하고 두 표기로 검색할 수 있습니다.
        """;
    internal const string Changes0417 = """
        • 선곡과 플레이 중에 ‘판독 중’ 안내가 잘못 표시되는 문제를 수정했습니다.
        • 프리스타일과 선곡 화면에서 난이도가 불확실할 때만 별 개수를 참고합니다.
        """;
    internal const string Changes0416 = """
        • 결과 화면을 캡처하면 오버레이에 판독 상태와 Enter 안내가 표시됩니다.
        • 곡과 성적이 확인되면 하단 키 안내가 뜨기 전에도 기록합니다.
        • 연속 화면을 비교하고 어두운 결과와 즐겨찾기 재킷을 더 잘 읽습니다.
        • 오픈 매치에서 본인 위치를 우선 확인해 닉네임 오독을 줄였습니다.
        • 1인 오픈 매치에서 곡 배경에 따라 결과를 놓치는 문제를 고쳤습니다.
        • 리와인드 사용 후 표시된 성적도 저장합니다. 설정에서 끌 수 있습니다.
        • 프리스타일과 온라인 매치의 결과 판독 시간을 줄였습니다.
        • 래더·VS의 점수판에서 같은 글자를 반복해서 읽는 작업을 줄여 CPU 사용량을 낮췄습니다.
        • 래더·VS에서 Alt+Tab 후에도 캡처한 라운드 정보를 이어서 판독합니다.
        • 어두운 대전 점수판과 동명 곡 인식, 일반 판정 MAX COMBO 재판독을 개선했습니다.
        • 다크 모드에서 플레이 상세를 열면 목록이 하얗게 변하는 문제를 고쳤습니다.
        """;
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
            version == "0.4.19" ? Changes0419 :
            version == "0.4.18" ? Changes0418 :
            version == "0.4.17" ? Changes0417 :
            version == "0.4.16" ? Changes0416 :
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
