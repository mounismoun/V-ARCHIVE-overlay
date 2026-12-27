using System.Windows;
using System.Windows.Interop;
using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Storage;
using Rect = OpenCvSharp.Rect;
namespace VTrack.Ui;

public partial class Overlay : Window
{
    IntPtr handle;
    Rect previous;
    int? corner;
    bool allowed;
    string? shown;
    internal JacketCache? Jackets { get; init; }
    public Overlay()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => { handle = new WindowInteropHelper(this).Handle; Desktop.Transparent(handle); };
    }

    void SetLoading(bool loading)
    {
        RecordPanel.Visibility = Visibility.Visible;
        MessagePanel.Visibility = Visibility.Collapsed;
        Card.Height = loading ? 94 : 184;
        ScoreRow.Height = new GridLength(loading ? 0 : 53);
        Scores.Visibility = Summary.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void PopulateMessage(string title, string body)
    {
        allowed = true;
        shown = null;
        corner = null;
        RecordPanel.Visibility = Visibility.Collapsed;
        MessagePanel.Visibility = Visibility.Visible;
        MessageTitle.Text = title;
        MessageBody.Text = body;
        MessagePanel.Measure(new Size(378, double.PositiveInfinity));
        Card.Height = Math.Clamp(MessagePanel.DesiredSize.Height + 6, 108, 198);
    }

    internal void PopulateLoading(Song track)
    {
        allowed = true;
        shown = null;
        corner = null;
        SetLoading(true);
        Cover.Source = Jackets?.Image(track.Title);
        Remote.Text = "";
        Song.Text = track.Name;
        Chart.Text = $"선택한 곡    ·    {track.Composer}";
    }

    internal void Populate(LedgerRow row,string name = "")
    {
        allowed = ResultStatus.Allowed(row);
        if (!allowed) { if (IsVisible) Hide(); return; }
        SetLoading(false);
        var p = row.Play;
        if (shown != p.Id) corner = null;
        shown = p.Id;
        Cover.Source = Jackets?.Image(p.Title);
        Song.Text = p.Name;
        Chart.Text = $"{p.Button}B    {p.Pattern}    ·    {Format.Judge(p.Judge)} 판정" +
            (p.Round != null ? $"    ·    {p.Mode}" : "");
        Rate.Text = Format.Rate(p.Rate);
        Combo.Text = p.Combo;
        Delta.Text = p.Prior == null ? "" : Format.Delta(p.Rate - p.Prior);
        Info.Text = p.Prior == null ? "비교 기록 없음" : $"이전 최고    {Format.Rate(p.Prior)}";
        Remote.Text = row.Status == States.Posted ? "✓ 갱신 완료" : row.Status;
        Player.Text = "DJMAX   " + (name.Length == 0 ? "닉네임 미확인" : name);
    }

    internal static Rect Position(Rect area, Preferences pref, uint dpi, Layout layout, ref int? locked, int height = 184)
    {
        if (area.Width < 360 || area.Height < 240) return default;
        double factor = Math.Min(Math.Min(area.Width * .46 / 380, area.Height * .46 / 184), Math.Max(1, dpi / 96d) * pref.Scale / 100);
        int w = (int)(factor * 380), h = (int)(factor * height), pad = Math.Max(8, (int)(factor * 16));
        int i = pref.Corner;
        if (pref.AvoidGear && layout.Gear != 0)
        {
            if (!locked.HasValue) locked = (layout.Gear == 1 && i % 2 == 0) || (layout.Gear == 3 && i % 2 == 1) ? i ^ 1 : i;
        }
        if (pref.AvoidGear && locked.HasValue) i = locked.Value;
        return new Rect(area.X + (i % 2 == 0 ? pad : area.Width - pad - w), area.Y + (i < 2 ? pad : area.Height - pad - h), w, h);
    }

    internal void Place(Rect area, Preferences pref, uint dpi, Layout layout)
    {
        if (!allowed || !pref.ShowOverlay) { if (IsVisible) Hide(); return; }
        if (!IsVisible || !pref.AvoidGear) corner = null;
        var target = Position(area, pref, dpi, layout, ref corner, (int)Card.Height);
        if (target.Width == 0) { if (IsVisible) Hide(); return; }
        Opacity = pref.Opacity / 100d;
        if (IsVisible && previous == target) return;
        if (!IsVisible) Show();
        if (Desktop.SetWindowPos(handle, new IntPtr(-1), target.X, target.Y, target.Width, target.Height, 0x0010 | 0x0040))
            previous = target;
    }
}
