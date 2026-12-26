using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Storage;

namespace VTrack.Tests;

internal static partial class Program
{
    // A real window, D3D capture and live frame timestamps. No game or remote writes.
    static int BattlePlayback()
    {
        var app = new App { TestHost = true };
        app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var source = new Image();
        var window = new Window
        {
            Title = "VTrack · 대전 인식 검사", WindowStyle = WindowStyle.None,
            Width = 1280, Height = 720, Left = 10, Top = 24, ShowActivated = false,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, Content = source
        };
        var animator = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        animator.Tick += (_, _) => source.Opacity = source.Opacity < 1 ? 1 : .998;
        var folder = Scratch();
        int code = 1;
        try
        {
            using var store = new Store(folder);
            var cfg = new Preferences { UserNo=7,Nick="fixture",GameNick="PLAYER" };
            store.Settings = cfg;
            var db = store.Songs();
            using var cts = new CancellationTokenSource();
            void Display(OpenCvSharp.Mat image)
            {
                using (image) source.Source = MonitorLoop.Bitmap(image);
            }
            Display(LobbySample(1280,"p1"));
            window.ContentRendered += async (_,_) =>
            {
                var handle = new WindowInteropHelper(window).Handle;
                var clock = Stopwatch.StartNew();
                int[] frames = new int[Enum.GetValues<Screen>().Length];
                var last = "";
                using var loop = new MonitorLoop(()=>db,()=>cfg,f =>
                {
                    if (f.Message != last) Console.WriteLine($"{clock.ElapsedMilliseconds} {f.Message} {f.Width}x{f.Height}");
                    last = f.Message;
                    Interlocked.Increment(ref frames[(int)f.Layout.Kind]);
                }, p =>
                {
                    bool valid = p.CanAuto(cfg) && p.Complete(db);
                    Console.WriteLine($"R{p.Round} {p.MatchMode} {p.Judge} valid={valid} {p.Reason}");
                    var row = store.Save(p,db,!valid,valid);
                    if (row == null || store.Attach(row.Play) != null) throw new Exception("save queue or images");
                },()=>handle,()=>handle,store.LeaveResult);
                animator.Start();
                var task = Task.Run(() => loop.Run(cts.Token));
                async Task AwaitFrames(Screen screen,int min)
                {
                    long deadline = clock.ElapsedMilliseconds + 9000;
                    while (Volatile.Read(ref frames[(int)screen]) < min)
                    {
                        if (clock.ElapsedMilliseconds > deadline) throw new TimeoutException($"missing {screen} frame");
                        if (task.IsCompleted) { await task; throw new Exception("capture ended early"); }
                        await Task.Delay(50);
                    }
                }
                try
                {
                    await AwaitFrames(Screen.Other,6);
                    for(int i = 1; i <= 2; ++i)
                    {
                        int previous = Volatile.Read(ref frames[(int)Screen.Round]);
                        Display(BoardSample(1280,2,i == 1 ? "HD" : "MX",false,i));
                        await AwaitFrames(Screen.Round,previous+6);
                        int results = Volatile.Read(ref frames[(int)Screen.MatchResult]);
                        Display(BoardSample(1280,2,"",true,i));
                        await AwaitFrames(Screen.MatchResult,results+5);
                    }
                    var plays = store.Recent(7);
                    Check(store.Counts(7)==(2,0,2) && plays.Count==2,"two rounds, two jobs, no duplicate");
                    Check(plays.All(p => p.Play.MatchMode=="vs" && p.Play.Side==1 && p.Play.Rate==9326 && p.Play.Breaks==1 &&
                        store.Captures(7,p.Play.Id).Count==2),"one panel and one summary per round");
                    Check(plays[0].Play is { Round:2,Judge:"MX" } && plays[1].Play is { Round:1,Judge:"HD" } &&
                        plays[0].Play.MatchId==plays[1].Play.MatchId,"two judgements in the same match");
                    async Task NewMatch(string role, string judge)
                    {
                        int menus = Volatile.Read(ref frames[(int)Screen.Other]);
                        Display(LobbySample(1280,role));
                        await AwaitFrames(Screen.Other,menus+6);
                        int boards = Volatile.Read(ref frames[(int)Screen.Round]);
                        Display(BoardSample(1280,3,judge,false));
                        await AwaitFrames(Screen.Round,boards+9);
                        int summaries = Volatile.Read(ref frames[(int)Screen.MatchResult]);
                        Display(BoardSample(1280,2,"",true));
                        await AwaitFrames(Screen.MatchResult,summaries+5);
                    }
                    await NewMatch("spectator","MX");
                    Check(store.Counts(7)==(2,0,2) && store.Captures(7).Count==4,"spectator is not a player");
                    await NewMatch("ladder","NM");
                    var third = store.Recent(7).First().Play;
                    Check(store.Counts(7)==(3,0,3) && third.MatchMode=="ladder" && third.Judge=="NM" &&
                        third.MatchId != plays[0].Play.MatchId && store.Captures(7,third.Id).Count==2,"fresh ladder after VS");
                    Console.WriteLine("PASS WGC, VS (R1 HD + R2 MX), spectator excluded, ladder NM, two shots and one queue item per round, no HTTP");
                    code=0;
                }
                catch (Exception e) { Console.WriteLine(e); }
                finally
                {
                    cts.Cancel();
                    try { await task; }
                    catch(Exception e) { code=1; Console.WriteLine(e); }
                    animator.Stop(); window.Close(); app.Shutdown();
                }
            };
            app.Run(window);
        }
        finally { Clean(folder); }
        return code;
    }
}
