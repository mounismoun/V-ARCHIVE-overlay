using System.Windows;
using System.Windows.Interop;
using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Storage;
using Rect = OpenCvSharp.Rect;
namespace VTrack.Ui;

internal record HudItem(string Code, string Name, string Rate, string Change, System.Windows.Media.Brush Color);
public partial class Overlay : Window
{
    IntPtr handle;
    public Overlay()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => { handle = new WindowInteropHelper(this).Handle; Desktop.Transparent(handle); };
    }
    internal void Populate(List<LedgerRow> recent, int count, int improvements, int review, string? notice)
    {
        var rows = recent.Take(5).Select(r => new Row(r)).ToArray();
        Count.Text = $"세션 {count}판   ·   갱신 {improvements}";
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Results.ItemsSource = rows.Select(r => new HudItem($"{r.Play.Button}B {r.Play.Pattern}",
            (r.Play.Judge == "NM" ? "" : r.Play.Judge == "HD" ? "[HJ] " : "[MJ] ") + r.Name, r.Rate, r.Change, r.DiffColor));
        string info = rows.Length == 0 ? "Ctrl + Shift + F9    표시 전환" : $"{rows[0].Combo}   ·   {rows[0].Status}";
        if (rows.Length > 0 && rows[0].Play.Prior != null) info += $"   ·   이전 {Format.Rate(rows[0].Play.Prior)}";
        Detail.Text = notice ?? (info + (review == 0 ? "" : $"   ·   검토 {review}"));
    }
    internal void Place(Rect area, Preferences pref, uint dpi, Layout layout)
    {
        if (area.Width < 360 || area.Height < 240) { Hide(); return; }
        var factor = Math.Min(Math.Min(area.Width * .46 / 366, area.Height * .46 / 244), Math.Max(1, dpi / 96d) * pref.Scale / 100);
        int w = (int)(factor * 366), h = (int)(factor * 244), pad = Math.Max(8, (int)(factor * 16));
        Rect target = default;
        foreach (int i in new[] { pref.Corner, pref.Corner ^ 1, pref.Corner ^ 2, pref.Corner ^ 3 })
        {
            var pos = new Rect(i % 2 == 0 ? pad : area.Width - pad - w, i < 2 ? pad : area.Height - pad - h, w, h);
            if (layout.Kind == Screen.Round && pos.IntersectsWith(layout.Frame)) continue;
            if (layout.Gear > 0 && layout.Kind is Screen.Round or Screen.Other)
            {
                int lane = (int)(area.Width * (layout.Gear switch { 1 => .18, 2 => .5, _ => .82 }));
                if (pos.Left < lane + area.Height * .24 && pos.Right > lane - area.Height * .24) continue;
            }
            target = pos; break;
        }
        if (target.Width == 0) { Hide(); return; }
        Opacity = pref.Opacity / 100d;
        if (!IsVisible) Show();
        Desktop.SetWindowPos(handle, new IntPtr(-1), area.X + target.X, area.Y + target.Y, w, h, 0x0010 | 0x0040);
    }
}
