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
    internal JacketCache? Jackets { get; init; }
    public Overlay()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => { handle = new WindowInteropHelper(this).Handle; Desktop.Transparent(handle); };
    }

    internal void Populate(LedgerRow? row, string? phase = null, Play? candidate = null)
    {
        var p = row?.Play ?? candidate;
        Cover.Source = Jackets?.Image(p?.Title);
        bool review = row?.Status == States.Review;
        bool failed = phase == "인식 실패";
        bool noRate = phase == "RATE 미확인";
        Phase.Text = phase ?? (review ? "인식 확인 필요" : row == null ? "결과 대기" : "인식 완료");
        Phase.Foreground = failed || noRate ? Row.Rose : review || p?.Conflict == true ? Row.Gold : Row.Mint;
        Song.Text = noRate ? "경기 중 정확도를 읽지 못했습니다" : failed ? "결과를 읽지 못했습니다" : p == null ? "플레이 결과를 기다립니다" :
            string.IsNullOrWhiteSpace(p.Name) ? "곡명 확인 필요" : p.Name;
        Chart.Text = p == null ? "" : (p.Round.HasValue ? $"R{p.Round}  " : p.OpenMatch ? "오픈  " : "") + p.ChartLabel;
        Rate.Text = Format.Rate(p?.Rate);
        Combo.Text = p?.Combo ?? "";
        Delta.Text = row == null || review ? "" : p!.Change;
        Delta.Foreground = p?.Improved == true ? Row.Mint : p?.Rate < p?.Prior ? Row.Rose : Row.Soft;
        Info.Text = noRate ? "결과 원점수만 감지됨  ·  자동 저장 안 함" :
            failed ? "Ctrl + Shift + F8로 다시 읽거나 이미지 열기" :
            phase?.StartsWith("재확인") == true ? "곡명과 재킷이 달라 다시 읽고 있습니다" :
            review ? "검토함  ·  " + row!.Note :
            row != null ? "로컬 저장 완료" + (p!.Prior.HasValue ? $"    ·    이전 최고 {Format.Rate(p.Prior)}" : "    ·    첫 기록") :
            candidate != null ? "표시된 값이 안정되면 저장합니다" : "결과가 나오면 자동으로 확인합니다";
        Remote.Text = row?.Status switch
        {
            States.Posted => "갱신 확인",
            States.Checking => "서버 확인 중",
            States.Recheck => "전송 결과 재조회 중",
            States.Pending => row.Attempts > 0 ? "전송 재시도 대기" : "전송 대기",
            States.Error => "전송 중단 · 상세 기록 확인",
            States.Unchanged => row.Note.StartsWith("서버 반영") ? "서버 반영 확인" : "기존 기록 유지",
            States.Review => "검토 전 전송 보류",
            States.Manual => "직접 전송 필요",
            States.Local when p?.Profile == 0 => "로컬 전용",
            States.Local when row.Note == "기존 기록 유지" => "기존 최고 유지 · 미전송",
            States.Local => "미전송 · 로컬 저장",
            _ => "미전송"
        };
        Remote.Foreground = row?.Status switch
        {
            States.Posted => Row.Mint, States.Error => Row.Rose,
            States.Pending or States.Checking or States.Manual or States.Review or States.Recheck => Row.Gold,
            _ => Row.Soft
        };
    }

    internal static Rect Position(Rect area, Preferences pref, uint dpi, Layout layout, ref int? locked)
    {
        if (area.Width < 360 || area.Height < 240) return default;
        double factor = Math.Min(Math.Min(area.Width * .46 / 380, area.Height * .46 / 184), Math.Max(1, dpi / 96d) * pref.Scale / 100);
        int w = (int)(factor * 380), h = (int)(factor * 184), pad = Math.Max(8, (int)(factor * 16));
        int i = pref.Corner;
        if (pref.AvoidGear && layout.Kind is Screen.Round or Screen.Other && layout.Gear != 0)
        {
            if (!locked.HasValue) locked = (layout.Gear == 1 && i % 2 == 0) || (layout.Gear == 3 && i % 2 == 1) ? i ^ 1 : i;
        }
        if (pref.AvoidGear && locked.HasValue) i = locked.Value;
        return new Rect(area.X + (i % 2 == 0 ? pad : area.Width - pad - w), area.Y + (i < 2 ? pad : area.Height - pad - h), w, h);
    }

    internal void Place(Rect area, Preferences pref, uint dpi, Layout layout)
    {
        if (!IsVisible || !pref.AvoidGear || layout.IsResult || layout.Kind == Screen.Select) corner = null;
        var target = Position(area, pref, dpi, layout, ref corner);
        if (target.Width == 0) { if (IsVisible) Hide(); return; }
        Opacity = pref.Opacity / 100d;
        if (IsVisible && previous == target) return;
        if (!IsVisible) Show();
        if (Desktop.SetWindowPos(handle, new IntPtr(-1), target.X, target.Y, target.Width, target.Height, 0x0010 | 0x0040))
            previous = target;
    }
}
