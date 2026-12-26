using System.Diagnostics;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VTrack.Recognition;
namespace VTrack.Capture;

internal sealed record Feed(IntPtr Hwnd,string Message,int Width=0,int Height=0,Layout Layout=default,
    Analysis? Scan=null,BitmapSource? Preview=null,long TimeMs=0);

internal sealed class MonitorLoop : IDisposable
{
    readonly Analyzer analyzer=new();
    readonly object ocrGate=new();
    readonly Func<Catalog> songs;
    readonly Func<Preferences> settings;
    readonly Action<Feed> update;
    readonly Action<Play> save;
    int manual;
    public MonitorLoop(Func<Catalog> db,Func<Preferences> config,Action<Feed> onFrame,Action<Play> onSave)
    {
        songs=db;settings=config;update=onFrame;save=onSave;
    }
    public void Request()=>Interlocked.Exchange(ref manual,1);
    internal static BitmapSource Bitmap(Mat bgr)
    {
        var image=BitmapSource.Create(bgr.Width,bgr.Height,96,96,System.Windows.Media.PixelFormats.Bgr24,null,
            bgr.Data,checked((int)bgr.Step()*bgr.Height),(int)bgr.Step());
        image.Freeze();return image;
    }
    public Feed Inspect(string path)
    {
        var cfg=settings();
        var bytes=File.ReadAllBytes(path);
        using var img=Cv2.ImDecode(bytes,ImreadModes.Color);
        if(img.Empty()||img.Width<150||img.Height<120)throw new InvalidDataException("분석할 수 없는 이미지입니다.");
        Analysis a;
        lock(ocrGate)a=analyzer.Read(img,songs(),cfg);
        if(a.Result!=null)
        {
            var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            a=a with{Result=a.Result with{Source="file",SourceId=hash,Reason=a.Result.Trusted?"파일에서 읽은 기록 확인":a.Result.Reason,
                Preview=cfg.KeepReviewImage?ReviewImage.Crops(img,a):null}};
        }
        using var marked=ReviewImage.Mark(img,a);
        return new(0,a.Result==null?"지원하는 결과 패널을 찾지 못했습니다.":a.Detail,img.Width,img.Height,a.Layout,a,Bitmap(marked));
    }

    public async Task Run(CancellationToken ct)
    {
        long lastPicture=0,lastFrame=0;
        int generation=-1,profile=-1;
        GameCapture? capture=null;
        Recognition.Tracker tracker=new();
        IntPtr game=0;
        var clock=Stopwatch.StartNew();
        string lastState="";
        void Pause(string state)
        {
            if(lastState==state)return;
            lastState=state;
            update(new Feed(game,state));
        }
        void End()
        {
            capture?.Dispose();capture=null;
            if(tracker.Flush() is {} pending)save(pending);
            tracker=new();game=0;generation=-1;
        }
        try
        {
            int delay=0;
            while(!ct.IsCancellationRequested)
            {
                await Task.Delay(delay,ct);
                delay=320;
                try
                {
                    var cfg=settings();
                    if(profile!=cfg.Profile)
                    {
                        tracker=new();profile=cfg.Profile;
                    }
                    if(game==0||!Desktop.IsWindow(game)||capture?.Closed==true)
                    {
                        End();
                        game=Desktop.FindGame();
                    }
                    if(game==0){Pause("DJMAX 실행을 기다리는 중");delay=1350;continue;}
                    if(Desktop.Client(game).Width<160||Desktop.GetForegroundWindow()!=game)
                    {
                        capture?.Dispose();capture=null;
                        tracker.ResetVotes();Pause("게임으로 돌아가면 감지를 재개합니다");delay=550;continue;
                    }
                    if(capture==null)
                    {
                        Pause("게임 창 연결 중");
                        capture=new GameCapture(game);
                        lastFrame=clock.ElapsedMilliseconds;generation=-1;
                        delay=90;
                        continue;
                    }
                    using var frame=capture.Next();
                    var now=clock.ElapsedMilliseconds;
                    if(generation!=capture.Revision){tracker.ResetVotes();generation=capture.Revision;}
                    if(frame==null)
                    {
                        delay=110;
                        if(now-lastFrame>4300)
                        {
                            Pause("새 프레임 대기 · 캡처 재연결 중");
                            capture.Dispose();capture=null;delay=850;
                        }
                        continue;
                    }
                    lastFrame=now;
                    bool force=Interlocked.Exchange(ref manual,0)!=0;
                    var layout=LayoutFinder.Find(frame,cfg.Gear);
                    Analysis? a=null;
                    var phase=layout.Label;
                    if(layout.Kind is Screen.Freestyle or Screen.Round)
                    {
                        if(!tracker.Settled||force||layout.Kind==Screen.Round)
                        {
                            lock(ocrGate)a=analyzer.Read(frame,songs(),cfg,layout);
                            if(a.Result!=null&&cfg.KeepReviewImage&&(!a.Result.Trusted||force))
                                a=a with{Result=a.Result with{Preview=ReviewImage.Crops(frame,a)}};
                        }
                        if(layout.Kind==Screen.Round){phase="대전 · 라운드 추적 중";delay=375;}
                        else {delay=tracker.Settled?340:105;phase=tracker.Settled?"결과 확인 완료":"결과 확인 중";}
                    }
                    if(ct.IsCancellationRequested||settings().Profile!=profile)continue;
                    foreach(var p in tracker.Observe(layout,a?.Result,now,force))save(p);
                    if(force&&a?.Result==null)phase="결과 패널을 찾지 못했습니다";
                    BitmapSource? preview=null;
                    if(a!=null&&(force||now-lastPicture>950||tracker.Settled))
                    {
                        using var marked=ReviewImage.Mark(frame,a);
                        preview=Bitmap(marked);lastPicture=now;
                    }
                    lastState="";
                    update(new Feed(game,phase,frame.Width,frame.Height,layout,a,preview,clock.ElapsedMilliseconds-now));
                }
                catch(OperationCanceledException)when(ct.IsCancellationRequested){break;}
                catch(Exception ex)
                {
                    capture?.Dispose();capture=null;
                    Pause($"캡처 재시도 · {ex.GetType().Name} 0x{ex.HResult:X8}");
                    delay=4200;
                }
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        finally{End();}
    }
    public void Dispose(){lock(ocrGate)analyzer.Dispose();}
}
