using System.Windows;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VTrack.Storage;
[assembly: InternalsVisibleTo("VTrack.Tests")]
namespace VTrack;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        // Installer callbacks must run before WPF, the single-instance mutex and the user DB.
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}

public partial class App : Application
{
    internal bool TestHost { get; init; }
    Mutex? instance;
    protected override void OnStartup(StartupEventArgs args)
    {
        base.OnStartup(args);
        if (TestHost) return;
        instance = new Mutex(true, @"Local\VTrack-DJMAX-Session", out bool created);
        if (!created)
        {
            instance.Dispose(); instance = null;
            MessageBox.Show("VTrack이 이미 실행 중입니다. 작업 표시줄에서 열어 주세요.", "VTrack");
            Shutdown(); return;
        }
        try
        {
            OpenCvSharp.Cv2.SetNumThreads(2);
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTrack");
            foreach (var file in new[] { "en.onnx", "en.txt", "korean.onnx", "korean.txt", "songs.json" })
                if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "Data", file))) throw new FileNotFoundException();
            var window = new MainWindow(new Store(path));
            MainWindow = window;
            window.Show();
        }
        catch (Exception e)
        {
            string reason = e is FileNotFoundException ? "필수 파일이 없습니다. VTrack 설치 프로그램을 다시 실행해 주세요." : "설치 폴더와 실행 환경을 확인해 주세요.";
            MessageBox.Show($"{reason}\n{e.GetType().Name} (0x{e.HResult:X8})", "VTrack 시작 오류");
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.ReleaseMutex(); instance?.Dispose();
        base.OnExit(e);
    }
}
