using System.Windows;
using System.Windows.Controls;
using VTrack.Ui;

namespace VTrack;
public partial class MainWindow
{
    string? trendKey, trendPlay;
    List<Row> points = [];
    List<Row> range = [];
    bool updatingTracks;
    void RefreshTrend()
    {
        if (!ready) return;
        range = (TrendFilter.Values with { Period = periods[1] }).Apply(history,DateTimeOffset.Now)
            .Where(r => r.Play.Rate != null && r.Play.Title != null && r.Play.Judge != null).ToList();
        var tracks = range.DistinctBy(r => r.Key).ToArray();
        updatingTracks = true;
        Tracks.ItemsSource = tracks;
        Tracks.SelectedItem = tracks.FirstOrDefault(r => r.Key == trendKey) ?? tracks.FirstOrDefault();
        updatingTracks = false;
        BuildSeries();
    }
    void SelectTrack(object sender,SelectionChangedEventArgs e)
    {
        if (!ready || updatingTracks) return;
        trendPlay = null; BuildSeries();
    }
    void BuildSeries()
    {
        var track = Tracks.SelectedItem as Row;
        bool available = track != null;
        NoTrend.Visibility = ShowWhen(!available);
        ResetTrend.Visibility = ShowWhen(periods[1] != 0 || TrendFilter.Values != new Criteria());
        NoTrend.Text = history.Count == 0 ? "한 곡을 플레이하면 첫 번째 점이 생깁니다.\nV-ARCHIVE에서 받은 최고 기록은 플레이 횟수에 포함되지 않습니다." :
            "선택한 조건에 맞는 로컬 기록이 없습니다.";
        ChartBorder.Visibility = TrendHeader.Visibility = SelectedPlay.Visibility = TrendStats.Visibility = ShowWhen(available);
        if (track == null) { points.Clear(); Chart.Set([],0); return; }
        trendKey = track.Key;
        Tracks.ToolTip = track.Info;
        points = range.Where(r => r.Key == trendKey).OrderBy(r => r.Play.At).ThenBy(r => r.Play.Id,StringComparer.Ordinal).ToList();
        int selected = points.FindIndex(p => p.Play.Id == trendPlay);
        Chart.Set(points,selected >= 0 ? selected : points.Count-1);
        ChartBest.Text = Format.Rate(points.Max(r => r.Play.Rate));
        ChartCount.Text = $"{points.Count:N0}회";
        ChartAverage.Text = Format.Rate((int)Math.Round(points.Average(r => r.Play.Rate!.Value)));
        ChartDiff.Text = Format.Delta(points[^1].Play.Rate - points[0].Play.Rate);
        ChartDates.Text = $"{points[0].Date:yy.MM.dd}  –  {points[^1].Date:yy.MM.dd}";
        TrendStats.Text = $"MAX COMBO   {points.Count(r => r.Play.Mc == true)}회     ·     PERFECT PLAY   {points.Count(r => r.Play.Rate == 10000)}회" +
            $"     ·     최근 {Math.Min(10,points.Count)}회 평균   {Format.Rate((int)Math.Round(points.TakeLast(10).Average(r => r.Play.Rate!.Value)))}" +
            (points.Any(r => r.Play.Reviewed) ? "     ·     수동 확인 포함" : "");
    }
    void SelectPoint(int index)
    {
        var r = points[index];
        trendPlay = r.Play.Id;
        PointNumber.Text = $"{index+1:N0}회차";
        PointLabel.Text = $"{r.Date:yy.MM.dd    HH:mm}      {r.Rate}      {r.Combo}      {r.Status}" + (r.Play.Reviewed ? " · 수동 확인" : "");
        PointImage.IsEnabled = Pictures(r.Play).Count > 0;
    }
    void OpenPoint(object sender,RoutedEventArgs e) => ShowDetails(points[Chart.Index]);
    void OpenPointCapture(object sender,RoutedEventArgs e) => ShowViewer(Pictures(points[Chart.Index].Play),0);
    void ToggleLine(object sender,RoutedEventArgs e)
    {
        Chart.MovingAverage = !Chart.MovingAverage;
        TrendLine.Content = Chart.MovingAverage ? "평균선 숨기기" : "최근 10회 평균선";
        Chart.InvalidateVisual();
    }
}
