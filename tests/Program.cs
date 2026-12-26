using VTrack.Recognition;
using OpenCvSharp;
using System.Diagnostics;
namespace VTrack.Tests;

internal static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Cv2.SetNumThreads(2);
        if(args.Length==0){Core();return 0;}
        if(args[0]=="--ui"){UI(args.ElementAtOrDefault(1));return 0;}
        if(args[0]=="--public")
        {
            using var api=new Archive.Api();
            var songs=api.Songs(default).GetAwaiter().GetResult().Songs;
            var batch=api.Get("DEV",6,default,1,0).GetAwaiter().GetResult();
            Console.WriteLine($"GET OK {songs.Songs.Length} songs, user {batch.UserNo}, records {batch.Count}");
            return 0;
        }
        if(args.FirstOrDefault()=="--window")return WindowProbe.Run(args.ElementAtOrDefault(1));
        using var engine=new Analyzer();
        var db=Catalog.Load();
        if(args[0]=="--cases")return Cases(engine,db,args[1],args.Skip(2).ToArray());
        foreach(string file in args)
        {
            using var img=Cv2.ImRead(file);
            if(img.Empty())throw new InvalidDataException("Empty image");
            var a=engine.Read(img,db,new());
            Console.WriteLine($"{Path.GetFileName(file)} · {a.Layout.Label} · {a.Detail} · {a.Result?.Reason}");
        }
        return 0;
    }
    // Local-only regression manifest, pipe separated. Never bundle real screenshots or names.
    static int Cases(Analyzer engine,Catalog db,string data,string[] sizes)
    {
        int errors=0;
        foreach(var size in sizes.Length>0?sizes:new[]{"original"})
        {
            int count=0,trusted=0,bad=0;
            var watch=Stopwatch.StartNew();
            foreach(var row in File.ReadLines(data))
            {
                var fields=row.Split('|');count++;
                using var src=Cv2.ImRead(fields[0]);
                using var mat=new Mat();
                if(size=="original")src.CopyTo(mat);
                else
                {
                    int[] dim=size.Split('x').Select(int.Parse).ToArray();
                    mat.Create(dim[1],dim[0],src.Type());
                    mat.SetTo(Scalar.Black);
                    double ratio=Math.Min((double)dim[0]/src.Width,(double)dim[1]/src.Height);
                    int width=(int)Math.Round(src.Width*ratio), height=(int)Math.Round(src.Height*ratio);
                    int x=(dim[0]-width)/2;
                    if(fields[1]=="Round")
                    {
                        width=(int)(width*.65);height=(int)(height*.65);
                        x=dim.Length>2?dim[2]:(dim[0]-width)/2;
                    }
                    using var box=new Mat(mat,new Rect(x,(dim[1]-height)/2,width,height));
                    Cv2.Resize(src,box,box.Size(),0,0,InterpolationFlags.Area);
                }
                var result=engine.Read(mat,db,new());
                var p=result.Result;
                string actual=result.Layout.Kind.ToString();
                if(p?.Battle==true)actual+=$"|{p.Round}|{p.Name}|{p.Button}|{p.Pattern}|{p.Judge}|{p.Left?.Rate}|{p.Right?.Rate}|{p.Left?.Breaks}|{p.Right?.Breaks}";
                else if(p!=null)actual+=$"|{p.Name}|{p.Button}|{p.Pattern}|{p.Rate}|{p.Breaks}|{p.Mc}";
                if(p?.Trusted==true)trusted++;
                if(actual!=string.Join("|",fields.Skip(1))||p is {Battle:false,Trusted:false})
                {
                    Console.WriteLine($"case {count} {actual} {p?.Reason}");
                    errors++;bad++;
                }
            }
            Console.WriteLine($"{size} tested={count} auto={trusted} failed={bad} {watch.Elapsed.TotalSeconds:F2}s");
        }
        return errors==0?0:1;
    }
}
