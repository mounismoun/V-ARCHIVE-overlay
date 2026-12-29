using OpenCvSharp;
using VTrack.Recognition;

namespace VTrack.Tests;

internal static partial class Program
{
    static int StabilityChecks(string[] args)
    {
        var timing = new Capture.ResultTiming(100,160,200,215,225,320);
        var report = timing.Report(345,350,360);
        Check(report.Contains("detectToStableMs=60\n") && report.Contains("queueMs=10\n") &&
            report.Contains("readMs=95\n") && report.Contains("detectToOverlayCallMs=260\n"),"result timing breakdown");
        using var sequential = new Analyzer();
        using var live = new Analyzer();
        var cfg = new Preferences { UserNo=7, GameNick="PLAYER" };
        var db = Catalog.Load();
        live.SetLiveCache(true,result:true);
        Screen[] kinds = [Screen.Freestyle,Screen.OpenDuel,Screen.OpenGroup,Screen.Team,Screen.OpenGroup];
        Check(args.Length>=6,"expected freestyle, duel, group, team and early group");
        foreach (var file in args.Skip(6))
        {
            using var source = Cv2.ImRead(file);
            using var gate = new ResultStability();
            foreach (int height in new[] {1440,1080,720,540})
            {
                using var image = source.Resize(new Size(height*16/9,height),0,0,InterpolationFlags.Area);
                var layout = LayoutFinder.Find(image);
                gate.Waiting(image,layout,0,out _);
                gate.Waiting(image,layout,40,out _);
                Check(Capture.ResultView.Observe(null,layout.Kind,gate.HasControls)==null,
                    $"no progress outside results {layout.Kind} {height}");
            }
        }
        for (int index=0;index<kinds.Length;index++)
        {
            using var original = Cv2.ImRead(args[index+1]);
            var reference = sequential.Read(original,db,cfg);
            for (int repeat=0;repeat<2;repeat++)
            {
                var actual = live.Read(original,db,cfg);
                Check(reference.Layout==actual.Layout && reference.Detail==actual.Detail &&
                    reference.Regions.SequenceEqual(actual.Regions) && reference.Result is { } a &&
                    actual.Result is { } b && a == (b with { Id=a.Id,At=a.At }),$"live OCR parity {index} {repeat}");
            }
            foreach (int h in new[]{1440,1080,720,540})
            {
                using var image = original.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
                var layout = LayoutFinder.Find(image);
                string id = $"{index} {layout.Kind} {h}";
                Check(layout.Kind==kinds[index],id);
                using var gate = new ResultStability();
                Check(gate.Waiting(image,layout,0,out _),"first frame "+id);
                if (index==4)
                {
                    Check(!ResultFooter.Match(image,layout) && !gate.Waiting(image,layout,40,out _),"stable without controls "+id);
                    Check(Capture.ResultView.Observe(null,layout.Kind,gate.HasControls)==null,"read silently before controls "+id);
                    continue;
                }
                Check(!gate.Waiting(image,layout,40,out var same) && same==null,"stable "+id);
                Check(Capture.ResultView.Observe(null,layout.Kind,gate.HasControls) is { Active:true },"progress on confirmed result "+id);
                Check(gate.Waiting(image,layout,600,out _),"stale "+id);
                gate.Reset();
                Check(gate.Waiting(image,layout,640,out _),"resume "+id);
                using var changed = image.Clone();
                Cv2.Rectangle(changed,layout.Field(1110,1190,310,130),Scalar.White,-1);
                Check(!gate.Waiting(changed,layout,680,out _),"ignore background "+id);

                int seat = index==3 ? LayoutFinder.TeamRow(image,layout)!.Value : 0;
                (int x,int y)[] common = [(1035,25),(948,25)];
                (int x,int y)[] fields = index switch
                {
                    0 => [..common,(2130,38),(1100,963),(1180,810),(1450,234)],
                    1 => [..common,(520,243),(1812,243),(421,1010),(1760,1010)],
                    2 => [..common,(370,243),(309,1010),(400,900),(702,342)],
                    _ => [(1740,130),(1602,125),(380,seat-39),(2090,seat-30),(1870,seat-27)]
                };
                long t = 680;
                foreach (var (x,y) in fields)
                {
                    image.CopyTo(changed);
                    using var patch = new Mat(changed,layout.Field(x,y,55,25));
                    patch.SetTo(patch.Mean().Val0>128 ? Scalar.Black : Scalar.White);
                    Check(gate.Waiting(changed,layout,t+=40,out _),"flash "+id+" "+x);
                    Check(gate.Waiting(image,layout,t+=40,out _),"flash clears "+id);
                    Check(!gate.Waiting(image,layout,t+=40,out _),"settles "+id);
                }
                int enter = index switch {0=>2379,3=>2241,_=>2347};
                image.CopyTo(changed);
                Cv2.Rectangle(changed,layout.Field(enter,1376,53,32),Scalar.White,-1);
                Cv2.Rectangle(changed,layout.Field(enter+10,1385,33,14),Scalar.Black,-1);
                Check(gate.Waiting(changed,layout,t+=40,out _),"fake key "+id);
                Check(gate.Waiting(image,layout,t+=40,out _),"new pair "+id);
                image.ConvertTo(changed,-1,.95,6);
                Check(!gate.Waiting(changed,layout,t+=40,out var best) && best!=null,"sharper first "+id);
                best?.Dispose();
                Check(!gate.Waiting(changed,layout,t+=40,out var again) && again==null,"no repeated vote "+id);
                Check(!gate.Waiting(image,default,t+=40,out _),"leave result "+id);
                Check(gate.Waiting(image,layout,t+40,out _),"return to result "+id);
            }
        }
        Console.WriteLine($"PASS {assertions} result footer and frame stability checks");
        return 0;
    }
}
