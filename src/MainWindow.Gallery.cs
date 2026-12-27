using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using VTrack.Storage;
using VTrack.Ui;

namespace VTrack;
public partial class MainWindow
{
    sealed record Photo(CaptureItem Item,Row? Row,double Height)
    {
        public DateTime Date => DateTimeOffset.FromUnixTimeMilliseconds(Item.At).LocalDateTime;
        public string Time => Date.ToString("HH:mm");
        public string Title => (Item.Pinned ? "보관  ·  " : "") + (Row?.Name ?? "곡 미확인");
        public string Subtitle => Row == null ? Item.Label : $"{Row.Chart}   ·   {Item.Label}";
        public string Placeholder => Item.Length == 0 ? "원본 파일 없음" : "미리보기 준비 중";
        public string PinText => Item.Pinned ? "보관 해제" : "보관함에 추가";
        public BitmapSource? Jacket => Row?.Jacket;
    }
    sealed record Strip(string Heading,Visibility ShowDate,Photo[] Cells);
    readonly Dictionary<string,BitmapSource> thumbs = [];
    readonly SemaphoreSlim decoders = new(2);
    List<CaptureItem> viewItems = [], filteredItems = [];
    int photoIndex;
    bool actualSize;
    void GalleryCacheClear()
    {
        filteredItems.Clear(); thumbs.Clear();
        CaptureGrid.ItemsSource = null; Large.Source = null;
        AllImages.IsChecked = true;
    }
    static BitmapSource? Decode(byte[] bytes,int width)
    {
        using var stream = new MemoryStream(bytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = stream;
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        if (width > 0) bmp.DecodePixelWidth = width;
        bmp.EndInit(); bmp.Freeze();
        return bmp;
    }
    static BitmapSource? LegacyImage(string? data)
    {
        if (data == null || data.Length > 16_000_000) return null;
        try { return Decode(Convert.FromBase64String(data),840); }
        catch { return null; }
    }
    BitmapSource? ReadImage(CaptureItem item,int width)
    {
        try { return store.Original(item) is byte[] bytes ? Decode(bytes,width) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.COMException) { return null; }
    }
    List<CaptureItem> Pictures(Play p) => store.Captures(p.Profile,p.Id)
        .Where(c => c.Length > 0).OrderBy(i => i.Kind == "summary").ToList();
    void RefreshGallery()
    {
        if (!ready || page != 3) return;
        var all = store.Captures(preferences.Profile);
        var byId = history.Concat(inbox).ToDictionary(r => r.Play.Id);
        var f = ImageFilter.Values;
        Usage.Text = $"전체 {all.Count(c => c.Length > 0):N0}장    ·    {CaptureItem.Bytes(all.Sum(i => i.Length))} / {CaptureItem.Bytes(preferences.LimitMb*1_000_000L)}";
        var photos = new List<Photo>();
        double height = Math.Max(124,((Gallery.ActualWidth > 0 ? Gallery.ActualWidth : 945)-60)/3*9/16);
        foreach (var item in all)
        {
            if (PinnedImages.IsChecked == true && !item.Pinned) continue;
            var linked = item.PlayIds.Select(id => byId.GetValueOrDefault(id)).OfType<Row>().ToArray();
            var row = linked.FirstOrDefault(r => f.Accept(r,long.MinValue));
            if (row == null && f != new Criteria()) continue;
            if (UnknownImages.IsChecked == true && linked.Any(r => r.Play.Title != null && !r.Play.Conflict)) continue;
            photos.Add(new(item,row,height));
        }
        if (ImageOrder.SelectedIndex == 1) photos.Reverse();
        filteredItems = photos.Select(i => i.Item).ToList();
        var strips = photos.GroupBy(p => p.Date.Date).SelectMany(day => day.Chunk(3).Select((cells,i) =>
            new Strip(day.Key.ToString("yyyy년 M월 d일"),ShowWhen(i == 0),cells))).ToList();
        ReplaceList(CaptureGrid,strips);
        ImageCount.Text = $"캡처 {photos.Count:N0}장";
        ResetCaptures.Visibility = ShowWhen(AllImages.IsChecked != true || f != new Criteria());
        NoCaptures.Visibility = ShowWhen(photos.Count == 0);
    }
    void ImageOptions(object sender,RoutedEventArgs e) { if (ready) RefreshGallery(); }
    void LoadThumb(object sender,RoutedEventArgs e)
    {
        var img = (Image)sender;
        img.DataContextChanged -= PhotoChanged;
        img.DataContextChanged += PhotoChanged;
        FetchThumb(img);
    }
    void UnloadThumb(object sender,RoutedEventArgs e)
    {
        var img = (Image)sender;
        img.DataContextChanged -= PhotoChanged;
        img.Source = null;
    }
    void PhotoChanged(object sender,DependencyPropertyChangedEventArgs e) => FetchThumb((Image)sender);
    async void FetchThumb(Image image)
    {
        image.Source = null;
        if (image.DataContext is not Photo cell) return;
        if (cell.Item.Length == 0) { thumbs.Remove(cell.Item.Hash); return; }
        if (thumbs.TryGetValue(cell.Item.Hash,out var cached)) { image.Source = cached; return; }
        try
        {
            await decoders.WaitAsync(lifetime.Token);
            try
            {
                if (!image.IsLoaded || !ReferenceEquals(image.DataContext,cell) || closing) return;
                var decoded = await Task.Run(() => ReadImage(cell.Item,480));
                if (decoded == null || !image.IsLoaded || !ReferenceEquals(image.DataContext,cell) || closing) return;
                while (thumbs.Count >= 72) thumbs.Remove(thumbs.Keys.First());
                thumbs[cell.Item.Hash] = decoded;
                image.Source = decoded;
            }
            finally { decoders.Release(); }
        }
        catch (OperationCanceledException) { }
    }
    void ViewCapture(object sender,RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Photo p })
            ShowViewer(filteredItems,filteredItems.FindIndex(c => c.Hash == p.Item.Hash));
    }
    void ShowViewer(List<CaptureItem> pics,int index)
    {
        if (pics.Count == 0) { Notify("저장된 원본이 없습니다."); return; }
        viewItems = pics.ToList();
        photoIndex = Math.Clamp(index,0,pics.Count-1);
        Viewer.Visibility = Visibility.Visible;
        Main.IsEnabled = Details.IsEnabled = false;
        Viewer.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        DisplayPhoto();
    }
    CaptureItem PhotoNow => viewItems[photoIndex];
    void DisplayPhoto()
    {
        var image = PhotoNow;
        actualSize = false;
        Large.Source = ReadImage(image,0);
        ShowZoom();
        MissingImage.Visibility = ShowWhen(Large.Source == null);
        var linked = image.PlayIds.Select(id => history.Concat(inbox).FirstOrDefault(r => r.Play.Id == id)).OfType<Row>().ToList();
        var row = linked.LastOrDefault();
        ViewerTitle.Text = $"{photoIndex+1} / {viewItems.Count}     ·     {row?.Name ?? "곡 미확인"}     {row?.Chart}";
        ViewerSub.Text = $"{DateTimeOffset.FromUnixTimeMilliseconds(image.At).LocalDateTime:yyyy.MM.dd   HH:mm:ss}    ·    {image.Label}    ·    {image.Size}";
        OpenLinked.Content = row?.Status == States.Review ? "검토함 열기" : linked.Count > 1 ? "관련 기록" : "기록 보기";
        OpenLinked.IsEnabled = row != null;
        OpenLinked.Tag = linked;
        Keep.Content = image.Pinned ? "보관 해제" : "보관";
        Remove.IsEnabled = !image.Protected;
        Remove.ToolTip = image.Protected ? "검토 중이거나 보관한 원본입니다." : null;
    }
    void ShowZoom()
    {
        PictureScroll.HorizontalScrollBarVisibility = PictureScroll.VerticalScrollBarVisibility = actualSize ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Large.Stretch = actualSize ? Stretch.None : Stretch.Uniform;
        Actual.Content = actualSize ? "화면 맞춤" : "원본 크기";
    }
    void Zoom(object sender,RoutedEventArgs e) { actualSize = !actualSize; ShowZoom(); }
    void NextCapture(object sender,RoutedEventArgs e) { photoIndex = (photoIndex+1)%viewItems.Count; DisplayPhoto(); }
    void PreviousCapture(object sender,RoutedEventArgs e) { photoIndex = (photoIndex+viewItems.Count-1)%viewItems.Count; DisplayPhoto(); }
    void CloseViewer(object sender,RoutedEventArgs e)
    {
        Viewer.Visibility = Visibility.Collapsed;
        Details.IsEnabled = true;
        Main.IsEnabled = !Details.IsVisible;
        Large.Source = null; viewItems.Clear();
    }
    void ShowOriginal(object sender,RoutedEventArgs e) => Explore(PhotoNow);
    void ViewLinked(object sender,RoutedEventArgs e)
    {
        if (OpenLinked.Tag is not List<Row> rows || rows.Count == 0) return;
        if (rows.Count == 1) GoToPlay(rows[0]);
        else
        {
            var links = new ContextMenu { PlacementTarget = OpenLinked };
            foreach (var r in rows.OrderBy(x => x.Play.Round))
            {
                var item = new MenuItem { Header = $"{r.Mode}    {r.Name}" };
                item.Click += (_,_) => GoToPlay(r);
                links.Items.Add(item);
            }
            links.IsOpen = true;
        }
    }
    void GoToPlay(Row row)
    {
        CloseViewer(this,new RoutedEventArgs());
        if (row.Status == States.Review)
        {
            CloseDetails(this,new RoutedEventArgs());
            ReviewTab.IsChecked = true; Inbox.SelectedItem = row; Inbox.ScrollIntoView(row);
        }
        else ShowDetails(row);
    }
    void PinPhoto(CaptureItem image)
    {
        store.Pin(image,!image.Pinned);
        if (Viewer.IsVisible) { viewItems[photoIndex] = image with { Pinned = !image.Pinned }; DisplayPhoto(); }
        RefreshGallery();
    }
    void DeletePhoto(CaptureItem image)
    {
        if (image.Protected) { Notify("검토 중이거나 보관한 화면은 삭제할 수 없습니다."); return; }
        if (!Confirm("이 캡처본을 삭제할까요? 플레이 기록은 유지됩니다.")) return;
        try
        {
            store.DeleteCapture(image);
            if (Viewer.IsVisible) CloseViewer(this,new RoutedEventArgs());
            thumbs.Remove(image.Hash);
            Reload();
        }
        catch (Exception ex) { Notify(Archive.Sync.SafeError(ex)); }
    }
    void KeepOriginal(object sender,RoutedEventArgs e) => PinPhoto(PhotoNow);
    void DeleteOriginal(object sender,RoutedEventArgs e) => DeletePhoto(PhotoNow);
    void PinFromMenu(object sender,RoutedEventArgs e) { if (sender is MenuItem { DataContext: Photo p }) PinPhoto(p.Item); }
    void RemoveFromMenu(object sender,RoutedEventArgs e) { if (sender is MenuItem { DataContext: Photo p }) DeletePhoto(p.Item); }
    void RevealFromMenu(object sender,RoutedEventArgs e) { if (sender is MenuItem { DataContext: Photo p }) Explore(p.Item); }
}
