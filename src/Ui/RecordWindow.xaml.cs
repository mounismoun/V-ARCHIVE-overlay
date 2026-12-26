using System.Windows;
using System.Globalization;
using System.Windows.Media.Imaging;
using System.Text.Encodings.Web;
using System.Text.Json;
using VTrack.Storage;
using VTrack.Archive;
namespace VTrack.Ui;

public partial class RecordWindow : Window
{
    readonly Catalog db;
    readonly Store store;
    readonly Play initial;
    readonly LedgerRow? row;
    readonly Preferences prefs;
    readonly bool editing;
    bool ready;
    internal string ActionText { get; private set; } = "";
    internal RecordWindow(Catalog catalog, Store storage, Preferences config, string session, LedgerRow? entry)
    {
        db = catalog; store = storage; prefs = config; row = entry;
        initial = row?.Play ?? new Play { Session = session, Profile = config.Profile, Judge = "NM", Source = "manual", Ended = true };
        editing = entry == null || entry.Status == States.Review;
        InitializeComponent();
        SourceInitialized += (_, _) => Capture.Desktop.DarkTitle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Heading.Text = entry == null ? "직접 입력" : editing ? "인식 결과 확인" : "플레이 상세";
        Explanation.Text = entry == null ? "직접 입력한 플레이는 로컬에 저장됩니다." : $"{new Row(entry).When}   ·   {initial.Mode}   ·   {entry.Status}    {entry.Note}";
        Keys.ItemsSource = new[] { "선택", "4B", "5B", "6B", "8B" };
        Pattern.ItemsSource = new[] { "선택", "NM · NORMAL", "HD · HARD", "MX · MAXIMUM", "SC" };
        Judge.ItemsSource = new[] { "선택", "일반 판정", "하드 판정", "맥스 판정" };
        Mc.ItemsSource = new[] { "선택", "달성", "미달성" };
        Keys.SelectedIndex = Array.IndexOf(Format.Buttons, initial.Button ?? 0) + 1;
        Pattern.SelectedIndex = Array.IndexOf(Format.Patterns, initial.Pattern) + 1;
        Judge.SelectedIndex = Array.IndexOf(Format.Judges, initial.Judge) + 1;
        Mc.SelectedIndex = initial.Mc == true ? 1 : initial.Mc == false ? 2 : 0;
        if (initial.Battle)
        {
            static string Label(string position, SideResult? side) => $"{position}    {side?.Nick}    {Format.Rate(side?.Rate)}    " +
                (side?.Raw != null ? $"원점수 {side.Raw}" : $"BREAK {side?.Breaks}");
            BattleSection.Visibility = Visibility.Visible;
            Side.ItemsSource = initial.MainPanel ? new[] { "본인 열 선택", Label("내 패널", initial.Left) } :
                new[] { "본인 열 선택", Label("왼쪽", initial.Left), Label("오른쪽", initial.Right) };
            Side.SelectedIndex = initial.Side;
            Round.Visibility = initial.OpenMatch ? Visibility.Collapsed : Visibility.Visible;
            Round.ItemsSource = new[] { "라운드", "1라운드", "2라운드", "3라운드", "4라운드", "5라운드" };
            Round.SelectedIndex = initial.Round ?? 0;
        }
        if (initial.Preview is string sheet)
        {
            ImageSection.Visibility = Visibility.Visible;
            using var stream = new MemoryStream(Convert.FromBase64String(sheet));
            var img = new BitmapImage(); img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.StreamSource = stream; img.EndInit(); img.Freeze();
            Sheet.Source = img;
        }
        EndCheck.Visibility = initial.Battle ? Visibility.Visible : Visibility.Collapsed;
        if (initial.OpenMatch) EndCheck.Content = "선택한 오픈 매치 결과가 내 기록임을 확인했습니다.";
        EndCheck.IsChecked = initial.Ended && (!initial.Battle || !editing);
        Rate.Text = initial.Rate.HasValue ? Format.Rate(initial.Rate).TrimEnd('%') : "";
        Breaks.Text = initial.Breaks?.ToString() ?? "";
        Query.Text = initial.Name;
        Populate(initial.Title);
        if (initial.Conflict && db.Get(initial.Jacket?.Title) is { } alternate)
        {
            AlternateJacket.Source = db.Jackets?.Image(alternate.Title);
            AlternateName.Text = "재킷 후보 선택   ·   " + alternate.Display;
            UseJacket.Visibility = Visibility.Visible;
        }
        Editor.IsEnabled = editing;
        Lookup.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        SongText.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        SongText.Text = db.Get(initial.Title)?.Display ?? initial.Name;
        Remove.Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
        Remove.IsEnabled = entry?.Status != States.Checking;
        Save.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        Send.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        Send.IsEnabled = !editing && prefs.Profile > 0 && entry?.Status is not (States.Checking or States.Posted or States.Pending or States.Recheck);
        ready = true; Update();
    }
    void Populate(int? id = null)
    {
        var list = db.Search(Query.Text.Trim()).ToList();
        if (id.HasValue && db.Get(id) is { } existing && !list.Contains(existing)) list.Insert(0, existing);
        SongList.ItemsSource = list;
        SongList.SelectedItem = id.HasValue ? db.Get(id) : list.Count == 1 ? list[0] : null;
    }
    void FindSong(object sender, RoutedEventArgs e) { if (ready) { Populate(); Update(); } }
    void ChooseJacket(object sender, RoutedEventArgs e)
    {
        if (db.Get(initial.Jacket?.Title) is not { } alternate) return;
        Query.Text = alternate.Name;
        Populate(alternate.Title);
        Update();
    }
    void ChooseSide(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        SideResult? r = Side.SelectedIndex switch { 1 => initial.Left, 2 => initial.Right, _ => null };
        Rate.Text = r?.Rate is int n ? Format.Rate(n).TrimEnd('%') : "";
        Breaks.Text = r?.Breaks?.ToString() ?? "";
        Mc.SelectedIndex = r?.Mc == true ? 1 : r?.Mc == false || r?.Breaks > 0 ? 2 : 0;
        if (initial.OpenMatch)
        {
            Keys.SelectedIndex = Array.IndexOf(Format.Buttons, r?.Button ?? 0) + 1;
            Pattern.SelectedIndex = Array.IndexOf(Format.Patterns, r?.Pattern) + 1;
        }
        EndCheck.IsChecked = false;
        Update();
    }
    void Changed(object sender, RoutedEventArgs e) { if (ready) Update(); }
    Play? Proposed()
    {
        if (!editing) return initial;
        if (SongList.SelectedItem is not Song song || Keys.SelectedIndex < 1 || Pattern.SelectedIndex < 1 || Judge.SelectedIndex < 1 || Mc.SelectedIndex < 1) return null;
        if (!decimal.TryParse(Rate.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
            || rate < 0 || rate > 100 || decimal.Round(rate, 2) != rate) return null;
        int? breaks = null;
        if (!string.IsNullOrWhiteSpace(Breaks.Text))
        {
            if (!int.TryParse(Breaks.Text, out int n) || n < 0 || n > 99999) return null;
            breaks = n;
        }
        int button = Format.Buttons[Keys.SelectedIndex - 1];
        string pattern = Format.Patterns[Pattern.SelectedIndex - 1];
        return initial with
        {
            Title = song.Title,
            Jacket = null,
            Name = song.Name,
            Button = button,
            Pattern = pattern,
            Judge = Format.Judges[Judge.SelectedIndex - 1],
            Rate = (int)(rate * 100),
            Breaks = breaks,
            Mc = Mc.SelectedIndex == 1,
            Side = initial.Battle ? Side.SelectedIndex : 0,
            Round = initial.Battle && !initial.OpenMatch ? Round.SelectedIndex : null,
            Ended = !initial.Battle || EndCheck.IsChecked == true,
            Reason = "",
            Reviewed = true,
            Trusted = false,
            Preview = null,
            Raw = initial.Battle ? SelectedRaw((int)(rate * 100)) : initial.Rate == (int)(rate * 100) ? initial.Raw : null,
            Left = null,
            Right = null
        };
    }
    int? SelectedRaw(int rate)
    {
        var r = Side.SelectedIndex == 1 ? initial.Left : initial.Right;
        return r?.Raw is int raw && raw / 100 == rate ? raw : null;
    }
    void Update()
    {
        DetailJacket.Source = db.Jackets?.Image(editing ? (SongList.SelectedItem as Song)?.Title : initial.Title);
        var p = Proposed();
        if (p == null || !p.Complete(db))
        {
            Save.IsEnabled = false;
            RequestPanel.Visibility = Visibility.Collapsed;
            Comparison.Text = p != null && db.Get(p.Title)?.ChartAt(p.Button, p.Pattern) == null ? "이 곡에 해당 버튼·패턴이 없습니다." : "필수 항목을 확인해 주세요.";
            Info.Text = initial.Battle ? "본인 열과 종료 여부를 확인하세요. BREAK와 콤보도 일치해야 합니다." : "곡명, 버튼, 패턴, 판정, 정확도(0~100), MAX COMBO를 확인하세요.";
            return;
        }
        var local = store.Local(p);
        var remote = store.Remote(p);
        string online = p.Judge != "NM" ? "판정별 조회 미제공" : p.Profile == 0 ? "계정 미연결" : remote == null ? "캐시 없음" : Format.Rate(remote.Rate) + (remote.Mc ? " MC" : "");
        Comparison.Text = $"로컬 최고   {Format.Rate(local?.Rate)}       V-ARCHIVE   {online}";
        var chart = db.Get(p.Title)?.ChartAt(p.Button, p.Pattern);
        Info.Text = $"Lv. {chart?.Level}   ·   {chart?.FloorName ?? "층 정보 없음"}   ·   {p.Combo}" + (p.Raw.HasValue ? $"   ·   원점수 {p.Raw}" : "") +
            (editing ? "\n저장 시 자동으로 전송되지 않습니다." : p.Profile == 0 ? "\n로컬 전용 기록입니다." : p.Judge != "NM" ? "\n특수 판정은 서버 최고 기록 확인 없이 직접 전송합니다." : "\n전송 직전에 서버 기록을 다시 확인합니다.");
        RequestPanel.Visibility = Visibility.Visible;
        RequestText.Text = JsonSerializer.Serialize(ScoreRequest.From(p, db), new JsonSerializerOptions(Format.Json) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Save.IsEnabled = true;
    }
    void Done(string message) { ActionText = message; DialogResult = true; }
    void SaveClick(object sender, RoutedEventArgs e)
    {
        if (Proposed() is not { } p || !editing || !p.Complete(db)) return;
        var saved = store.Save(p, db, false, false, row != null);
        if (saved != null) Done($"{p.Name}   {Format.Rate(p.Rate)}    ·    로컬 저장 완료");
    }
    void SendClick(object sender, RoutedEventArgs e)
    {
        if (row == null || editing) return;
        try
        {
            if (new Vault().Load(prefs.Profile) == null) { MessageBox.Show(this, "설정에서 account.txt를 먼저 연결해 주세요.", "인증키 필요"); return; }
            var extra = initial.Judge == "NM" ? "정확도 또는 MAX COMBO만 좋아진 경우도 포함됩니다." : "특수 판정은 서버 기록과 비교하지 않고 등록을 요청합니다.";
            if (MessageBox.Show(this, $"{prefs.Nick} 계정으로 다음 기록을 전송할까요?\n\n{initial.Name}\n{initial.ChartLabel}    {Format.Rate(initial.Rate)}    {initial.Combo}\n\n{extra}", "V-ARCHIVE 전송 확인", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            store.Enqueue(initial.Id, prefs.Profile); Done("전송 대기열에 추가했습니다.");
        }
        catch (Exception ex) { MessageBox.Show(this, Sync.SafeError(ex), "전송 오류"); }
    }
    void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (row == null || MessageBox.Show(this, "이 기록과 대기 중인 전송을 PC에서 삭제할까요? V-ARCHIVE에 등록된 기록은 유지됩니다.", "기록 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        store.Delete(initial.Id, prefs.Profile); Done("로컬에서 삭제했습니다.");
    }
}
