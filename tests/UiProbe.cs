using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VTrack.Ui;
using VTrack.Storage;
using VTrack.Capture;
namespace VTrack.Tests;
internal static partial class Program
{
    static void Render(FrameworkElement root,string folder,string file)
    {
        root.UpdateLayout();
        root.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        var surface=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        surface.Render(root);
        var encode=new PngBitmapEncoder();
        encode.Frames.Add(BitmapFrame.Create(surface));
        using var stream=File.Create(Path.Combine(folder,file+".png"));
        encode.Save(stream);
    }
    static void Open(Window w)
    {
        w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.Left=-18000;w.Top=-18000;
        w.ShowInTaskbar=w.ShowActivated=false;
        w.Show();
    }
    static void UI(string? file)
    {
        var folder=Path.GetFullPath(".test/ui-"+Guid.NewGuid().ToString("N"));
        var app=new App();app.InitializeComponent();app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        using var s=new Store(folder);
        var db=s.Songs();
        var w=new MainWindow(s,true);
        Open(w);var root=(FrameworkElement)w.Content;
        Render(root,folder,"home");
        var record=new Play{Name="DIE IN",Title=553,Button=6,Pattern="SC",Judge="NM",Rate=9938,Mc=true,Ended=true,Breaks=0,Reason="검토 항목 예시"};
        for(int i=0;i<6;i++)s.Save(record with{Id=Guid.NewGuid().ToString("N"),Rate=9938+i,At=record.At+1000*i},db,false,false);
        s.Save(record,db,true,false);
        w.ReviewTab.IsChecked=true;
        Render(root,folder,"review");
        w.HomeTab.IsChecked=true;
        Render(root,folder,"history");
        w.Search.Text="NO RESULTS";
        Check(w.PlayList.Items.Count==0,"search");
        w.Search.Clear();
        w.OptionsTab.IsChecked=true;
        Render(root,folder,"settings");
        w.ScanTab.IsChecked=true;
        Render(root,folder,"scan");
        var edit=new RecordWindow(db,s,s.Settings,"ui",s.Get(record.Id));
        Open(edit);
        Render((FrameworkElement)edit.Content,folder,"edit");
        Check(edit.Save.IsEnabled,"review form");
        edit.Close();
        var details=new RecordWindow(db,s,s.Settings,"ui",s.Recent(0)[0]);
        Open(details);
        Render((FrameworkElement)details.Content,folder,"details");
        details.Close();
        if(file!=null)
        {
            using var loop=new MonitorLoop(()=>db,()=>new Preferences(),_=>{},_=>{});
            var f=loop.Inspect(file);
            Check(f.Scan?.Result!=null&&f.Preview!=null,"file read");
            w.Preview.Source=f.Preview;w.NoPreview.Visibility=Visibility.Collapsed;
            w.ScanDetail.Text=f.Scan?.Detail;
            Render(root,folder,"preview");
        }
        var hud=new Overlay();
        hud.Populate(s.Recent(0),6,4,1,null);
        Open(hud);
        Render((FrameworkElement)hud.Content,folder,"hud");hud.Close();
        w.HomeTab.IsChecked=true;w.Width=940;w.Height=590;
        Render(root,folder,"small");
        w.Close();app.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        Console.WriteLine(folder);
        Console.WriteLine("PASS UI");
    }
}
