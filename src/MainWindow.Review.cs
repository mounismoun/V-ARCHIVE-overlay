using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using VTrack.Archive;
using VTrack.Storage;
using VTrack.Recognition;
using VTrack.Ui;

namespace VTrack;
public partial class MainWindow
{
    sealed record Option(Song Song,BitmapSource? Jacket,string Description)
    {
        public string Info => Song.Display;
        public string Name => Song.Name;
    }
    sealed record PatternOption(int Button,string Pattern,int Level)
    {
        public override string ToString() => $"{Button}B    {Pattern}   {Level}";
    }
    Row? currentReview;
    List<CaptureItem> reviewImages = [];
    int proofIndex;
    bool filling;
    readonly object recheckGate = new();
    CancellationTokenSource? batchRetry;
    volatile bool manualRetry;
    static bool RetryCandidate(Row r) => r.Play.Source == "live" && !r.Play.Reviewed;
    HashSet<string> retryIds = [];
    void RefreshRetryIds()
    {
        retryIds.Clear();
        if (!inbox.Any(RetryCandidate)) return;
        var sources = store.Captures(preferences.Profile,reviewOnly:true)
            .Where(i => i.Length > 0).SelectMany(i => i.PlayIds.Select(id => (id,i.Kind))).ToHashSet();
        foreach (var row in inbox.Where(RetryCandidate))
            if (sources.Contains((row.Play.Id,row.Play.Round == null ? "result" : "panel")))
                retryIds.Add(row.Play.Id);
    }
    internal void CheckReviewPrompt(string version,string? recognitionRelease)
    {
        if (store.RecordVersion(preferences.Profile,version) && version == recognitionRelease && inbox.Count > 0)
            RefreshPrompt();
    }
    void RefreshPrompt()
    {
        RefreshRetryIds();
        RetryPrompt.Visibility = ShowWhen(retryIds.Count > 0 && !manualRetry);
        RetryMessage.Text = $"검토함에 미확인 기록이 {inbox.Count:N0}건 있습니다. 인식 기능이 개선된 경우 재판독을 시도해 보세요.";
    }
    void DismissPrompt(object sender,RoutedEventArgs e) => RetryPrompt.Visibility = Visibility.Collapsed;
    void PromptRetry(object sender,RoutedEventArgs e)
    {
        if (manualRetry) return;
        ReviewTab.IsChecked = true;
        RereadAll(sender,e);
    }
    void UpdateReviewButtons()
    {
        StartRetry.IsEnabled = ReviewEdits.IsEnabled = !manualRetry;
        RetryAll.Content = batchRetry == null ? "일괄 원본 재판독" : "중지";
        RetryAll.IsEnabled = batchRetry != null ? !batchRetry.IsCancellationRequested :
            !manualRetry && retryIds.Count > 0;
        ReviewTotal.Visibility = ShowWhen(batchRetry == null);
    }
    void FillReviews()
    {
        if (!ready) return;
        RefreshRetryIds();
        UpdateReviewButtons();
        ReviewPanel.Visibility = ShowWhen(inbox.Count > 0);
        NoReviews.Visibility = ShowWhen(inbox.Count == 0);
        if (Inbox.ItemsSource is List<Row> previous && previous.Select(x => x.Item).SequenceEqual(inbox.Select(x => x.Item))) return;
        var id = currentReview?.Play.Id;
        filling = true;
        Inbox.ItemsSource = inbox;
        filling = false;
        Inbox.SelectedItem = inbox.Find(x => x.Play.Id == id) ?? inbox.FirstOrDefault();
        if (inbox.Count == 0) currentReview = null;
    }
    void ChooseReview(object sender,SelectionChangedEventArgs e)
    {
        if (filling || Inbox.SelectedItem is not Row r) return;
        currentReview = r;
        ReviewReason.Text = ReviewIssues.Describe(r.Play, r.Note);
        reviewImages = Pictures(r.Play);
        proofIndex = 0;
        DisplayProof();
        var p = r.Play;
        SetAction(ReviewAction,NextStep(ReviewReason.Text,p));
        ReadOnlyScore.Text = $"{p.ChartLabel}\n정확도    {r.Rate}       {r.Combo}" + (p.Raw != null ? $"\n원점수    {p.Raw:N0}" : "");
        CorrectionSearch.Clear();
        CorrectionSearch.ToolTip = "곡명 또는 작곡가 검색";
        FindOptions();
    }
    void DisplayProof()
    {
        var r = currentReview!;
        var image = reviewImages.ElementAtOrDefault(proofIndex);
        ReviewPicture.Source = image == null ? LegacyImage(r.Play.Preview) : ReadImage(image,1100);
        NoProof.Visibility = ShowWhen(ReviewPicture.Source == null);
        NextProof.Visibility = ShowWhen(reviewImages.Count > 1);
        ReviewOriginal.IsEnabled = image != null && image.Length > 0;
        RetryScan.IsEnabled = RetryCandidate(r) && reviewImages.Any(i => i.Kind == (r.Play.Round == null ? "result" : "panel"));
        ReviewTime.Text = $"{r.Date:MM.dd   HH:mm}    ·    {r.Mode}" + (image == null ? "" : $"    ·    {image.Label}");
    }
    void SwapProof(object sender,RoutedEventArgs e)
    {
        if (reviewImages.Count == 0) return;
        proofIndex = (proofIndex+1)%reviewImages.Count;
        DisplayProof();
    }
    void ReviewZoom(object sender,RoutedEventArgs e) => ShowViewer(reviewImages,proofIndex);
    void FilterCorrection(object sender,TextChangedEventArgs e) { if (ready) FindOptions(); }
    void FindOptions()
    {
        if (currentReview == null) return;
        var p = currentReview.Play;
        var query = CorrectionSearch.Text.Trim();
        var list = catalog.Search(query);
        if (query.Length == 0) list = list.OrderBy(s => s.Title == p.Title ? 0 : s.Title == p.Jacket?.Title ? 1 : 2);
        Choices.ItemsSource = list.Select(s =>
        {
            var label = s.Title == p.Jacket?.Title && !p.Jacket.Agrees ? "재킷 후보  ·  " : s.Title == p.Title ? "곡명 후보  ·  " : "";
            return new Option(s,store.Jackets.Image(s.Title),label+s.Composer+"  ·  "+s.PackName);
        }).ToList();
        Choices.SelectedIndex = -1;
        ChartChoice.ItemsSource = null;
        CheckCorrection(ChartChoice,new RoutedEventArgs());
    }
    void PickCorrection(object sender,SelectionChangedEventArgs e)
    {
        if (currentReview is not { } r || Choices.SelectedItem is not Option chosen) return;
        var options = (from b in Format.Buttons from p in Format.Patterns
                       let chart = chosen.Song.ChartAt(b,p) where chart != null
                       select new PatternOption(b,p,chart.Level)).ToList();
        ChartChoice.ItemsSource = options;
        ChartChoice.SelectedItem = options.Find(x => x.Button == r.Play.Button && x.Pattern == r.Play.Pattern);
        CheckCorrection(sender,e);
    }
    void CheckCorrection(object sender,RoutedEventArgs e)
    {
        if (!ready || currentReview == null) return;
        var p = currentReview.Play;
        bool enough = p.Rate is >= 0 and <= 10000 && p.Breaks is not < 0 && p.Mc.HasValue && p.Ended && Format.Judges.Contains(p.Judge) &&
            (!p.Battle || p.Side is 1 or 2 && p.IdentitySeen && (p.OpenMatch || p.ResultsMatched && p.Round is >= 1 and <= 9)) && !(p.Mc == true && p.Breaks > 0) && (p.Rate != 10000 || p.Mc == true);
        CorrectionFields.Visibility = ConfirmLocal.Visibility = ShowWhen(enough);
        ConfirmLocal.IsEnabled = enough && Choices.SelectedItem != null && ChartChoice.SelectedItem != null;
        ReviewAdvice.Text = enough ? "곡과 채보를 선택하면 이 PC에만 저장됩니다." :
            !RetryScan.IsEnabled ? "저장에 필요한 정보와 재판독할 원본이 없습니다." :
            p.AwaitingReveal || p.ShortResult || ReviewReason.Text.Contains("연출 완료") ? ReviewIssues.EnterTip :
            "곡을 선택해도 기록을 확정할 수 없습니다. 원본을 다시 읽거나 검토함에 보관해 주세요.";
    }
    void SaveCorrection(object sender,RoutedEventArgs e)
    {
        if (!ConfirmLocal.IsEnabled || currentReview == null || Choices.SelectedItem is not Option option || ChartChoice.SelectedItem is not PatternOption choice) return;
        try
        {
            if (store.Correct(currentReview.Play.Id,preferences.Profile,catalog,option.Song,choice.Button,choice.Pattern) != null)
                Notify("수동 확인한 기록을 이 PC에 저장했습니다.");
            Reload();
        }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
    }
    void Reject(object sender,RoutedEventArgs e)
    {
        if (currentReview == null || !Confirm("이 항목을 검토함에서 제외할까요? 캡처는 보관 용량이 허용하는 동안 남습니다.")) return;
        store.Exclude(currentReview.Play.Id,preferences.Profile); Reload();
    }
    async void Reread(object sender,RoutedEventArgs e)
    {
        if (manualRetry || currentReview is not { } review) return;
        manualRetry = true;
        UpdateReviewButtons();
        var cfg = preferences;
        try
        {
            var work = Task.Run(() =>
            {
                using var analyzer = new Analyzer();
                lock (recheckGate) return Recheck.Apply(store,catalog,cfg,review.Play,analyzer,true,lifetime.Token);
            });
            tasks.Add(work);
            var saved = await work;
            if (closing || cfg.Profile != preferences.Profile) return;
            Notify(saved?.Status == States.Pending ? "원본 검증 완료 · V-ARCHIVE 등록을 요청했습니다." :
                saved != null ? "원본을 다시 읽었습니다." : "저장된 원본에서 추가로 확인할 수 있는 정보가 없습니다.");
            Reload();
        }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
        finally { manualRetry = false; UpdateReviewButtons(); }
    }
    async void RereadAll(object sender,RoutedEventArgs e)
    {
        if (batchRetry != null)
        {
            batchRetry.Cancel();
            UpdateReviewButtons();
            return;
        }
        if (manualRetry) return;
        RefreshRetryIds();
        UpdateReviewButtons();
        var targets = inbox.Where(r => retryIds.Contains(r.Play.Id)).Reverse().Select(r => r.Play.Id).ToArray();
        if (targets.Length == 0 || !Confirm($"검토함 {targets.Length:N0}건의 원본을 다시 읽을까요?\n\n" +
            "검증을 통과한 기록은 V-ARCHIVE에 자동으로 전송됩니다. 원본이 없거나 확인이 필요한 기록은 검토함에 남습니다.\n\n" +
            "중지해도 이미 등록을 요청한 기록은 유지됩니다.")) return;
        DismissPrompt(sender,e);
        await RunReviewBatch(targets);
    }
    internal async Task RunReviewBatch(string[] targets)
    {
        if (manualRetry || closing || targets.Length == 0) return;
        var cfg = preferences;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        batchRetry = stop;
        manualRetry = true;
        UpdateReviewButtons();
        BatchStatus.Visibility = Visibility.Visible;
        void ShowProgress(Recheck.BatchResult state)
        {
            if (batchRetry == stop && cfg.Profile == preferences.Profile)
                BatchStatus.Text = $"원본 재판독 {state.Processed:N0} / {targets.Length:N0}건    ·    등록 요청 {state.Queued:N0}건";
        }
        ShowProgress(default);
        try
        {
            var work = Task.Run(() =>
            {
                lock (recheckGate)
                    return Recheck.Batch(store,catalog,cfg,targets,p => Ui(() => ShowProgress(p)),stop.Token);
            });
            tasks.Add(work);
            var result = await work;
            if (closing || cfg.Profile != preferences.Profile) return;
            string summary = result.Processed < targets.Length ? "중지" : "완료";
            summary += $" {result.Processed:N0}건  ·  등록 요청 {result.Queued:N0}건";
            if (result.Skipped > 0) summary += $"  ·  건너뜀 {result.Skipped:N0}건";
            if (result.Errors > 0) summary += $"  ·  오류 {result.Errors:N0}건";
            BatchStatus.Text = summary;
            Notify("원본 재판독 " + summary);
        }
        catch (Exception ex)
        {
            BatchStatus.Text = "일괄 재판독 중단";
            Notify(Sync.SafeError(ex));
        }
        finally
        {
            batchRetry = null;
            manualRetry = false;
            UpdateReviewButtons();
            Reload();
        }
    }
    async Task RecheckInbox(CancellationToken ct)
    {
        using var analyzer = new Analyzer();
        bool changed = false;
        foreach (var r in store.Recent(preferences.Profile,true).Where(r => r.Play.Title == null || r.Play.Conflict || r.Play.Reason.Contains("곡명")))
        {
            ct.ThrowIfCancellationRequested();
            if (playing || manualRetry) break;
            try
            {
                lock (recheckGate)
                {
                    if (manualRetry) break;
                    changed |= Recheck.Apply(store,catalog,preferences,r.Play,analyzer,false,ct) != null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCvSharp.OpenCVException) { }
            await Task.Delay(150,ct);
        }
        if (changed) Ui(Reload);
    }
}
