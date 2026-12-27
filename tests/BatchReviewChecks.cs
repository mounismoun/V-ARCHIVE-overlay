using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Storage;

namespace VTrack.Tests;

internal static partial class Program
{
    static void BatchReviewChecks(Analyzer analyzer,Catalog db,string first,string second)
    {
        var folder = Scratch();
        try
        {
            using var store = new Store(folder);
            var cfg = store.Settings = new Preferences { UserNo = 7 };
            Play Review(string path)
            {
                using var image = Cv2.ImRead(path);
                var play = analyzer.Read(image,db,cfg).Result!;
                Check(Recognition.Tracker.VerifiedFrame(play),"use a confirmed original for review");
                return play with { Trusted=false, StableReadings=1, Mc=null, Breaks=null,
                    Picture=new(File.ReadAllBytes(path),play.At,"result") };
            }
            void Add(Play p)
            {
                Check(store.Save(p,db,true,false)?.Status == States.Review && store.Attach(p) == null,"seed review");
            }
            var a = Review(first);
            var b = Review(second);
            Add(a);
            Add(b);
            Add(a with { Id="missing", Picture=null });
            Add(a with { Id="mismatch", Raw=a.Raw+1 });
            Add(a with { Id="foreign", Profile=8 });
            Add(a with { Id="excluded" });
            string[] ids = [a.Id, "missing", "mismatch", "foreign", "excluded", b.Id];
            store.Exclude("excluded",7);
            Add(a with { Id="arrived-later" });
            using var stop = new CancellationTokenSource();
            var partial = Recheck.Batch(store,db,cfg,ids,_ => stop.Cancel(),stop.Token);
            Check(partial == new Recheck.BatchResult(1,1,0,0) && store.Counts(7).Pending==1,
                "cancel keeps confirmed work and leaves remaining rows alone");
            var progress = new List<Recheck.BatchResult>();
            var completed = Recheck.Batch(store,db,cfg,ids,progress.Add,default);
            Check(completed == new Recheck.BatchResult(6,1,5,0) &&
                progress.Select(p=>p.Processed).SequenceEqual(Enumerable.Range(1,6)),"resume and skip stale or invalid entries");
            Check(store.Counts(7)==(2,3,2) && store.Counts(8)==(0,1,0) &&
                store.Get("excluded")?.Status==States.Excluded && store.Get("arrived-later")?.Status==States.Review,
                "only confirmed review IDs and the active profile can change");
            Check(Recheck.Batch(store,db,cfg,ids,_=>{},default).Queued==0 && store.Counts(7).Pending==2,
                "repeat does not duplicate registration");
            store.Settings = cfg with { UserNo=8 };
            Check(Recheck.Batch(store,db,cfg,["arrived-later"],_=>{},default).Processed==0,
                "profile switch stops review");
            Console.WriteLine("PASS batch review, cancellation, progress, resume, profile isolation, two local jobs, no network");
        }
        finally { Clean(folder); }
    }
}
