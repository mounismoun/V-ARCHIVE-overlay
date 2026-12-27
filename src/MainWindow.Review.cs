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
    void FillReviews()
    {
        if (!ready) return;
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
        RetryScan.IsEnabled = r.Play.Source == "live" && reviewImages.Count > 0;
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
        bool enough = p.Rate.HasValue && p.Mc.HasValue && p.Ended && p.Judge != null &&
            (!p.Battle || p.Side > 0 && p.IdentitySeen && (p.OpenMatch || p.ResultsMatched)) && !(p.Mc == true && p.Breaks > 0) && (p.Rate != 10000 || p.Mc == true);
        ConfirmLocal.IsEnabled = enough && Choices.SelectedItem != null && ChartChoice.SelectedItem != null;
        ReviewAdvice.Text = enough ? "곡과 채보를 선택하면 이 PC에만 저장됩니다." :
            p.Mc == null && !p.Battle ? "콤보 여부가 확인되지 않아 곡을 선택해도 저장할 수 없습니다." :
            "기록을 확정할 수 없어 캡처만 보관합니다.";
    }
    void SaveCorrection(object sender,RoutedEventArgs e)
    {
        if (currentReview == null || Choices.SelectedItem is not Option option || ChartChoice.SelectedItem is not PatternOption choice) return;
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
    bool Reprocess(Analyzer ocr,Play p,bool explicitRetry = false)
    {
        var cfg = preferences;
        var db = catalog;
        var read = Recheck.Read(store,db,cfg,p,ocr,explicitRetry);
        if (read == null || read.Profile != preferences.Profile || lifetime.IsCancellationRequested) return false;
        bool allow = read.Complete(db) && read.CanAuto(cfg);
        return store.Save(read,db,!allow,allow,true) != null;
    }
    async void Reread(object sender,RoutedEventArgs e)
    {
        if (currentReview is not { } review) return;
        RetryScan.IsEnabled = false;
        try
        {
            var work = Task.Run(() => { using var analyzer = new Analyzer(); return Reprocess(analyzer,review.Play,true); });
            tasks.Add(work);
            bool found = await work;
            Notify(found && store.Get(review.Play.Id)?.Status != States.Review ? "원본 검증 완료 · V-ARCHIVE 등록을 요청했습니다." :
                found ? "원본을 다시 읽었습니다." : "저장된 원본에서 추가로 확인할 수 있는 정보가 없습니다.");
            Reload();
        }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
        finally { RetryScan.IsEnabled = true; }
    }
    async Task RecheckInbox(CancellationToken ct)
    {
        using var analyzer = new Analyzer();
        bool changed = false;
        foreach (var r in store.Recent(preferences.Profile,true).Where(r => r.Play.Title == null || r.Play.Conflict || r.Play.Reason.Contains("곡명")))
        {
            ct.ThrowIfCancellationRequested();
            if (playing) break;
            try { changed |= Reprocess(analyzer,r.Play); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCvSharp.OpenCVException) { }
            await Task.Delay(150,ct);
        }
        if (changed) Ui(Reload);
    }
}
