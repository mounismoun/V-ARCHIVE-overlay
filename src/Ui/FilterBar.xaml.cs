using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VTrack.Storage;
namespace VTrack.Ui;

public partial class FilterBar : UserControl
{
    bool mute = true;
    Catalog? catalog;
    internal event Action? Changed;
    internal Criteria Values => new(Search:Query.Text.Trim(),Button:ButtonBox.SelectedIndex > 0 ? Format.Buttons[ButtonBox.SelectedIndex-1] : null,
        Pattern:Choice(Pattern),Dlc:Choice(Dlc),Level:Level.SelectedIndex > 0 ? Level.SelectedIndex : null,
        Judge:Judge.SelectedIndex > 0 ? Format.Judges[Judge.SelectedIndex-1] : null, Mode:Choice(Mode),Status:Choice(Status),
        Title:(SongBox.SelectedItem as Song)?.Title);
    static string? Choice(ComboBox c) => c.SelectedIndex > 0 ? c.SelectedItem?.ToString() : null;
    public FilterBar()
    {
        InitializeComponent();
        Fill(ButtonBox,"모든 버튼",Format.Buttons.Select(v => $"{v}B"));
        Fill(Pattern,"모든 난이도",Format.Patterns);
        Fill(Judge,"모든 판정",Format.Judges.Select(v => Format.Judge(v) + " 판정"));
        Fill(Mode,"모든 모드",["프리스타일","오픈 매치","팀 매치","래더","VS","대전"]);
        Fill(Status,"모든 상태",[States.Posted,States.Unchanged,States.Pending,States.Checking,States.Manual,States.Error,States.Local]);
        Fill(Level,"모든 레벨",Enumerable.Range(1,15).Select(n => $"Lv. {n}"));
        mute = false;
    }
    internal void IncludeReview() => Fill(Status,"모든 상태",Status.Items.Cast<string>().Skip(1).Append(States.Review));
    static void Fill(ComboBox c,string label,IEnumerable<string> items)
    {
        var old = c.SelectedItem;
        c.ItemsSource = items.Prepend(label).ToArray();
        c.SelectedIndex = old != null && c.Items.Contains(old) ? c.Items.IndexOf(old) : 0;
    }
    internal void Load(Catalog data)
    {
        mute = true;
        catalog = data;
        Fill(Dlc,"모든 DLC",data.Songs.Select(s => s.PackName).Distinct().Order());
        Songs((SongBox.SelectedItem as Song)?.Title);
        Notify(false);
        mute = false;
    }
    void Songs(int? title)
    {
        if (catalog == null) return;
        var songs = catalog.Search(Query.Text.Trim()).ToArray();
        SongBox.ItemsSource = songs.Cast<object>().Prepend("모든 곡").ToArray();
        SongBox.SelectedIndex = title == null ? 0 : Array.FindIndex(songs,s => s.Title == title) + 1;
    }
    void SearchChanged(object sender,TextChangedEventArgs args)
    {
        if (mute) return;
        mute = true; Songs(null); mute = false;
        Notify();
    }
    void Pick(object sender,SelectionChangedEventArgs args) { if (!mute) Notify(); }
    void ClearSearch(object sender,RoutedEventArgs args) => Query.Clear();
    void Toggle(object sender,RoutedEventArgs args) => Advanced.Visibility = Advanced.IsVisible ? Visibility.Collapsed : Visibility.Visible;
    void ClearAll(object sender,RoutedEventArgs args) => Reset();
    internal void Reset(bool notify = true)
    {
        mute = true;
        Query.Clear(); Songs(null);
        foreach (var box in new[] { ButtonBox,Pattern,Dlc,Level,Judge,Mode,Status }) box.SelectedIndex = 0;
        mute = false; Notify(notify);
    }
    void Notify(bool notify = true)
    {
        bool empty = Query.Text.Length == 0;
        Prompt.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = !empty ? Visibility.Visible : Visibility.Collapsed;
        var advanced = new[] { SongBox,Level,Judge,Mode,Status }.Count(b => b.SelectedIndex > 0);
        ActiveCount.Text = advanced > 0 ? $"  {advanced}" : "";
        Extra.SetResourceReference(ForegroundProperty,advanced > 0 ? "Accent" : "Ink");
        Extra.SetResourceReference(BackgroundProperty,advanced > 0 ? "Tint" : "Bg");
        if (notify) Changed?.Invoke();
    }
}
