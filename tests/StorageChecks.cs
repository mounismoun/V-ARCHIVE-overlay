using Microsoft.Data.Sqlite;
using VTrack.Storage;
using VTrack.Ui;
using VTrack.Archive;
namespace VTrack.Tests;

internal static partial class Program
{
    static void StorageChecks(Play sample,Catalog db)
    {
        string folder = Scratch();
        try
        {
            using var s = new Store(folder);
            s.Settings = new() { UserNo = 7, Nick = "fixture" };
            Check(s.Settings.LimitMb==2000 && s.Dark==false,"default capacity and theme");
            var a = sample with { Id="shared1",Picture=new([1,2,3],sample.At,"summary") };
            var b = sample with { Id="shared2",Picture=a.Picture,Trusted=false };
            s.Save(a,db,false,false); s.Save(b,db,true,false);
            Check(s.Attach(a)==null && s.Attach(b)==null,"linked both images");
            var shared = s.Captures(7).Single();
            Check(shared.Protected && shared.Length==3 && shared.PlayIds.Length==2,"unique size and review protection");
            Throws<InvalidDataException>(() => s.DeleteCapture(shared));
            Check(s.Captures(8).Count == 0 && s.CapturePath(shared with { File="../bad" }) == null,"no path escape or profile leakage");
            string path = s.CapturePath(shared)!;
            var stray = Path.Combine(s.CaptureFolder(7),"user.jpg");
            File.WriteAllBytes(stray,[9,8,7,6]);
            Check(s.PreviewLimit(7,500).Used == 3,"external files ignored");
            var plan = s.PreviewLimit(7,10000);
            Check(s.Settings.LimitMb==2000 && plan.Limit==10000000000L,"preview is nondestructive, decimal gigabytes");
            s.ApplyLimit(plan);
            Check(s.Settings.LimitMb==10000,"upper bound");
            s.ApplyLimit(s.PreviewLimit(7,500));
            Check(s.Settings.LimitMb==500,"lower bound");
            Throws<ArgumentOutOfRangeException>(() => s.PreviewLimit(7,499));
            Throws<ArgumentOutOfRangeException>(() => s.PreviewLimit(7,10001));
            var active = shared with { Length=420000000L,Review=false };
            var old = active with { Hash="old",At=active.At-1,Length=200000000L };
            var pinned = active with { Hash="pinned",Pinned=true,Length=100000000L };
            var foreign = active with { Profile=8,Hash="alien" };
            var drop = CleanupPlan.For(7,[active,old,pinned,foreign],520000000L);
            Check(drop.Possible && drop.Remove.Single()==old && drop.Used==720000000 && drop.Freed==200000000,"oldest completed dropped first");
            Check(!CleanupPlan.For(7,[active with { Review=true },pinned],500000000L).Possible,"protected quota");
            Check(CleanupPlan.For(7,[active,pinned],520000000L).Remove.Length == 0,"exactly full no cleanup");
            s.Pin(shared,true);
            s.Exclude("shared2",7);
            Check(s.Counts(7)==(1,0,0) && s.Captures(7).Single().Pinned,"exclude without removing evidence");
            Throws<InvalidDataException>(() => s.DeleteCapture(shared));
            s.Pin(shared,false);
            File.WriteAllBytes(path,[2,2,2]);
            Check(s.Original(shared) == null,"modified captures cannot be reprocessed");
            Throws<InvalidDataException>(() => s.DeleteCapture(shared));
            File.Delete(path);
            Check(s.PreviewLimit(7,500).Used==0,"external deletion excluded from capacity");
            Check(s.Attach(a)==null && File.Exists(path),"restore missing file");
            s.DeleteCapture(shared);
            Check(!File.Exists(path) && File.Exists(stray) && s.Get(a.Id)!=null && s.Captures(7).Count==0,"delete managed capture only");
            var c = a with { Id="full" };
            s.Save(c,db,false,true);
            Directory.Delete(s.CaptureFolder(7),true);
            File.WriteAllText(s.CaptureFolder(7),"test obstruction");
            Check(s.Attach(c)!=null && s.Get(c.Id)?.Status==States.Pending,"cannot save image does not lose a play");
            s.Settings = s.Settings.PinName("local");
            s.Activate(s.Profile(8) with { Nick="fixture2" });
            Check(s.Settings.GameNick.Length==0 && s.Settings.LimitMb==2000 && s.Counts(8)==(0,0,0) && s.Take(7)==null,"separate profiles and uploads");
            s.Activate(s.Profile(7));
            Check(s.Settings.GameNick=="local" && s.Settings.LimitMb==500,"per-profile preferences restored");
            s.Merge(new RemoteSet(true,7,"fixture",6,2,[new(0,"NM",99.78m,false,null),new(0,"NM",97.11m,true,null,"HD")]));
            Check(s.Remote(sample)?.Rate==9978 && s.Remote(sample with {Judge="HD"})?.Rate==9711 &&
                s.Remote(sample with { Judge="MX" })==null,"separate remote judge basis");
            var recs = s.Counts(7);
            s.Merge(new RemoteSet(true,7,"fixture",6,1,[new(0,"NM",99.90m,true,null)]));
            Check(s.Counts(7)==recs && s.Remote(sample with { Judge="HD" })?.Rate==9711,"remote snapshot never creates plays or overwrites other judge");
        }
        finally { Clean(folder); }
        folder = Scratch();
        try
        {
            using (var first = new Store(folder))
            {
                first.Settings = new() { UserNo = 7, Nick = "fixture" };
                Check(first.Save(sample, db, false, true, visibleResult:true) != null, "save visible screen");
            }
            using (var restarted = new Store(folder))
            {
                var again = sample with { Id="again", Session="new" };
                Check(restarted.Save(again,db,false,true,visibleResult:true)==null && restarted.Counts(7)==(1,0,1),
                    "restart during the same result does not enqueue twice");
                restarted.LeaveResult(8);
                Check(restarted.Save(again,db,false,true,visibleResult:true)==null,"another account cannot release latch");
                restarted.LeaveResult(7);
                Check(restarted.Save(again,db,false,true,visibleResult:true)!=null && restarted.Counts(7)==(2,0,2),
                    "identical next play counts separately");
            }
        }
        finally { Clean(folder); }
        Migration(sample);
        var now = DateTimeOffset.Now;
        Check(Criteria.Start(4,now)==now.AddHours(-24).ToUnixTimeMilliseconds() && Criteria.Start(3,now)==now.AddDays(-7).ToUnixTimeMilliseconds(),"rolling day and week");
        var march = new DateTimeOffset(new DateTime(2024,3,31,15,0,0,DateTimeKind.Local));
        Check(DateTimeOffset.FromUnixTimeMilliseconds(Criteria.Start(2,march)).LocalDateTime.Day==29,"calendar month end");
        var row = new Row(new(sample,States.Posted,""),db);
        var filter = new Criteria(Search:row.Author,Button:6,Pattern:"NM",Dlc:row.Dlc,Level:row.Level,Judge:"NM",Title:0);
        Check(filter.Accept(row,0) && !(filter with { Button=4 }).Accept(row,0) && !(filter with { Judge="MX" }).Accept(row,0),"combined filters");
        Check(row.Dlc=="RESPECT","pack code translated");
        using var csv = new StringWriter();
        MainWindow.WriteCsv(csv,[new Row(new(sample with { Name="=danger,\"song",Title=null,Player="private" },States.Local,""),db)]);
        Check(csv.ToString().Contains("'=danger") && !csv.ToString().Contains("private"),"escaped and limited CSV export");
    }

    static void Migration(Play sample)
    {
        var folder = Scratch();
        try
        {
            string file = Path.Combine(folder,"vtrack.db");
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=file,Pooling=false }.ToString()))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                  CREATE TABLE meta(k TEXT PRIMARY KEY,v TEXT NOT NULL);
                  INSERT INTO meta VALUES('prefs','{"userNo":7,"nick":"fixture","gameNick":"old","autoUpload":true,"buttons":[6]}');
                  CREATE TABLE remote(profile INTEGER,title INTEGER,button INTEGER,pattern TEXT,rate INTEGER,mc INTEGER,PRIMARY KEY(profile,title,button,pattern));
                  INSERT INTO remote VALUES(7,0,6,'NM',9900,0);
                  CREATE TABLE plays(id TEXT PRIMARY KEY,profile INTEGER,ts INTEGER,session TEXT,title INTEGER,button INTEGER,pattern TEXT,judge TEXT,rate INTEGER,mc INTEGER,data TEXT,state TEXT,note TEXT,sourceId TEXT,roundId TEXT,UNIQUE(profile,sourceId),UNIQUE(profile,roundId));
                  INSERT INTO plays VALUES('old',7,0,'s',0,6,'NM','NM',9957,1,$data,'전송 대기','',NULL,'match/1');
                  CREATE TABLE queue(id TEXT PRIMARY KEY REFERENCES plays(id) ON DELETE CASCADE,attempts INTEGER DEFAULT 0,due INTEGER DEFAULT 0,approved INTEGER DEFAULT 0,uncertain INTEGER DEFAULT 0);
                  INSERT INTO queue(id) VALUES('old');
                  """;
                cmd.Parameters.AddWithValue("$data",Format.Encode(sample with { Id="old",Source="file" }));
                cmd.ExecuteNonQuery();
            }
            using (var store = new Store(folder))
            {
                Check(store.Settings is { GameNick:"old",ReadProfile:false,FixedNick:"old" } &&
                    store.Remote(sample)?.Rate==9900 && store.Counts(7)==(1,0,0),"v0.3 migration keeps name/history and drops old queue");
                Check(File.Exists(store.Backup) && store.Get("old")?.Status==States.Local,"durable verified backup");
            }
            using var again = new Store(folder);
            Check(again.Backup==null && again.Take(7)==null,"no second migration");
        }
        finally { Clean(folder); }
    }
}
