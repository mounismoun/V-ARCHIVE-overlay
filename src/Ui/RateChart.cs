using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VTrack.Ui;

// One sample per local play. The rendering surface stays a single WPF visual.
public sealed class RateChart : FrameworkElement
{
    IReadOnlyList<Row> rows = [];
    int selected;
    const double left = 54, right = 36, top = 33, bottom = 51;
    internal event Action<int>? Picked;
    internal bool MovingAverage { get; set; }
    internal int Index => selected;
    internal int Count => rows.Count;
    internal void Set(IReadOnlyList<Row> items,int index)
    {
        rows = items;
        selected = Math.Clamp(index,0,Math.Max(0,rows.Count-1));
        InvalidateVisual();
        if (items.Count > 0) Picked?.Invoke(selected);
    }
    double PlotWidth => Math.Max(1,ActualWidth-left-right);
    double X(double i) => left + (rows.Count <= 1 ? PlotWidth/2 : PlotWidth*i/(rows.Count-1));
    int PointAt(double x) => (int)Math.Round(Math.Clamp((x-left)/PlotWidth,0,1)*Math.Max(0,rows.Count-1));
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (rows.Count > 0) Choose(PointAt(e.GetPosition(this).X));
        e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (rows.Count == 0) return;
        var i = PointAt(e.GetPosition(this).X);
        var r = rows[i];
        string label = $"{i+1}회차    {r.Date:yyyy.MM.dd HH:mm}\n{r.Rate}     {r.Combo}     {r.Status}";
        if (!Equals(ToolTip,label)) ToolTip = label;
        if (e.LeftButton == MouseButtonState.Pressed) Choose(i);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (rows.Count == 0) return;
        if (e.Key == Key.Home) Choose(0);
        else if (e.Key == Key.End) Choose(rows.Count-1);
        else if (e.Key is Key.Left or Key.Right) Choose(selected + (e.Key == Key.Left ? -1 : 1));
        else return;
        e.Handled = true;
    }
    internal void Choose(int index)
    {
        if (rows.Count == 0) return;
        selected = Math.Clamp(index,0,rows.Count-1);
        Picked?.Invoke(selected); InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 180 || ActualHeight < 125 || rows.Count == 0) return;
        Brush Color(string key) => (Brush)FindResource(key);
        var line = new Pen(Color("Line"),1);
        var accent = Color("Accent");
        var muted = Color("Muted");
        var family = (FontFamily)FindResource("Face");
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s,Brush b) => new(s,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
            new Typeface(family,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),12.5,b,dpi);
        void Center(string s,double x,double y)
        {
            var label = Text(s,muted);
            dc.DrawText(label,new Point(x-label.Width/2,y));
        }
        double h = ActualHeight-top-bottom;
        var values = rows.Select(r => (double)r.Play.Rate!.Value).ToArray();
        double low = values.Min(), high = values.Max();
        double step = new double[] { 1,2,5,10,20,25,50,100,200,250,500,1000,2000,2500 }.First(d => d*4 >= Math.Max(4,high-low));
        double min = Math.Max(0,Math.Floor(low/step)*step);
        if (min+step*4 < high) step *= 2;
        min = Math.Clamp(Math.Floor((low+high-4*step)/(2*step))*step,0,Math.Max(0,10000-step*4));
        if (min + step*4 < high) min += step;
        double max = Math.Min(10000,min+step*4);
        double Y(double rate) => top + h*(max-rate)/(max-min);
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        for (int n = 0; n <= 4; n++)
        {
            var value = min + (max-min)*n/4;
            var y = Y(value);
            var label = Text((value/100).ToString("F2",CultureInfo.InvariantCulture),muted);
            dc.DrawText(label,new Point(0,y-label.Height/2));
            dc.DrawLine(line,new Point(left-4,y),new Point(ActualWidth-right+5,y));
        }
        int ticks = Math.Min(rows.Count,Math.Max(2,(int)(PlotWidth/63)));
        for (int i = 0; i < ticks; ++i)
        {
            int n = (int)Math.Round((rows.Count-1d)*i/Math.Max(1,ticks-1));
            Center((n+1).ToString(),X(n),ActualHeight-bottom+9);
        }
        Center("플레이 횟수 (회)",ActualWidth/2,ActualHeight-21);
        void Line(double[] series, Pen pen)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(X(0),Y(series[0])),false,false);
                for (int i = 1; i < series.Length; i++) ctx.LineTo(new Point(X(i),Y(series[i])),true,true);
            }
            geometry.Freeze();
            dc.DrawGeometry(null,pen,geometry);
        }
        if (MovingAverage && values.Length > 1)
        {
            double sum = 0;
            var avg = new double[values.Length];
            for (int i = 0; i < avg.Length; i++)
            {
                sum += values[i]-(i < 10 ? 0 : values[i-10]);
                avg[i] = sum/Math.Min(10,i+1);
            }
            Line(avg,new Pen(muted,1.4) { DashStyle = DashStyles.Dash });
        }
        Line(values,new Pen(accent,2.25) { LineJoin = PenLineJoin.Round });
        if (rows.Count <= PlotWidth/11)
        {
            var ring = new Pen(accent,2);
            for (int i = 0; i < rows.Count; ++i)
                dc.DrawEllipse(Color("Bg"),ring,new Point(X(i),Y(values[i])),4,4);
        }
        var point = new Point(X(selected),Y(values[selected]));
        dc.DrawLine(new Pen(accent,1) { DashStyle=DashStyles.Dot },point,new Point(point.X,top+h));
        dc.PushOpacity(.2);
        dc.DrawEllipse(accent,null,point,11,11); dc.Pop();
        dc.DrawEllipse(accent,new Pen(Color("Bg"),1.8),point,6,6);
        var active = Text(rows[selected].Rate,Color("Bg"));
        double width = active.Width+19;
        double x = Math.Clamp(point.X-width/2,0,ActualWidth-width);
        dc.DrawRoundedRectangle(Color("Ink"),null,new Rect(x,point.Y-33,width,24),5,5);
        dc.DrawText(active,new Point(x+9.5,point.Y-22-active.Height/2));
    }
}
