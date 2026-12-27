using System.Diagnostics;
using System.Security.Cryptography;

namespace VTrack.Storage;

internal record CaptureItem(int Profile, string Hash, string File, long At, string Kind, bool Pinned, bool Review,
    string[] PlayIds, long Length)
{
    public bool Protected => Pinned || Review;
    public string Label => Kind switch { "panel" => "점수판", "summary" => "대전 결과", _ => "결과 화면" };
    public string Size => Bytes(Length);
    public static string Bytes(long n) => n >= 1_000_000_000 ? $"{n / 1_000_000_000d:0.###} GB" :
        n > 0 && n < 1_000_000 ? $"{Math.Ceiling(n / 1000d):N0} KB" : $"{n / 1_000_000d:0.##} MB";
}

internal record CleanupPlan(int Profile, long Used, long Limit, CaptureItem[] Remove, bool Possible)
{
    public long Freed => Remove.Sum(c => c.Length);
    public static CleanupPlan For(int profile, IEnumerable<CaptureItem> images, long limit)
    {
        var files = images.Where(i => i.Profile == profile && i.Length > 0).DistinctBy(i => i.Hash).ToList();
        long used = files.Sum(i => i.Length);
        long left = used;
        var remove = new List<CaptureItem>();
        foreach (var file in files.Where(i => !i.Protected).OrderBy(i => i.At).ThenBy(i => i.Hash))
        {
            if (left <= limit) break;
            remove.Add(file); left -= file.Length;
        }
        return new(profile,used,limit,remove.ToArray(),left <= limit);
    }
}

internal sealed partial class Store
{
    public string CaptureFolder(int profile)
    {
        if (profile < 0) throw new ArgumentOutOfRangeException(nameof(profile));
        return Path.Combine(Root, "Captures", profile.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    public string EnsureFolder(int profile)
    {
        var path = CaptureFolder(profile);
        foreach (var dir in new[] { Path.Combine(Root,"Captures"),path })
        {
            var info = Directory.CreateDirectory(dir);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("연결된 폴더는 사용할 수 없습니다.");
        }
        return path;
    }
    public string? CapturePath(CaptureItem item)
    {
        if (item.Profile < 0 || item.Hash.Length != 64 || !item.Hash.All(char.IsAsciiHexDigit) ||
            item.File != FileName(item.At, item.Hash)) return null;
        string folder = CaptureFolder(item.Profile);
        var path = Path.Combine(folder,item.File);
        try
        {
            if (!File.Exists(path) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(Path.Combine(Root,"Captures")).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    static string FileName(long at, string hash) => $"{DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime:yyyyMMdd_HHmmss_fff}_{hash[..16]}.jpg";
    public bool Explore(int profile, CaptureItem? selected = null)
    {
        if (profile != Settings.Profile || selected != null && selected.Profile != profile) throw new InvalidOperationException();
        var folder = EnsureFolder(profile);
        string? path = selected == null ? null : CapturePath(selected);
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, Arguments = path == null ? $"\"{folder}\"" : $"/select,\"{path}\"" })?.Dispose();
        return selected == null || path != null;
    }
    public List<CaptureItem> Captures(int profile, string? id = null, bool reviewOnly = false)
    {
        lock (gate)
        {
            var list = new List<CaptureItem>();
            using var query = Cmd("""
                SELECT c.hash,c.file,c.ts,c.kind,c.pinned,MAX(CASE WHEN p.state=$1 THEN 1 ELSE 0 END),group_concat(p.id)
                FROM captures c LEFT JOIN links x ON c.profile=x.profile AND c.hash=x.hash
                LEFT JOIN plays p ON p.id=x.id AND p.profile=c.profile
                WHERE c.profile=$0 AND ($2 IS NULL OR EXISTS(SELECT 1 FROM links l WHERE l.profile=c.profile AND l.hash=c.hash AND l.id=$2))
                GROUP BY c.profile,c.hash HAVING ($3=0 OR MAX(CASE WHEN p.state=$1 THEN 1 ELSE 0 END)=1)
                ORDER BY c.ts DESC,c.file
                """,profile, States.Review,id,reviewOnly ? 1 : 0);
            using var r = query.ExecuteReader();
            while (r.Read())
            {
                var item = new CaptureItem(profile,r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetString(3),
                    r.GetBoolean(4),r.GetBoolean(5),r.IsDBNull(6) ? [] : r.GetString(6).Split(','),0);
                if (CapturePath(item) is string path)
                {
                    try { item = item with { Length = new FileInfo(path).Length }; }
                    catch (FileNotFoundException) { }
                }
                list.Add(item);
            }
            return list;
        }
    }
    public byte[]? Original(CaptureItem item)
    {
        if (CapturePath(item) is not string path) return null;
        using var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (file.Length is <= 0 or > 64_000_000) return null;
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes)) == item.Hash ? bytes : null;
    }
    public void Pin(CaptureItem item, bool pin)
    {
        lock (gate)
        {
            if (Settings.Profile != item.Profile) return;
            Exec("UPDATE captures SET pinned=$2 WHERE profile=$0 AND hash=$1",item.Profile,item.Hash,pin);
        }
    }
    public void DeleteCapture(CaptureItem item)
    {
        lock (gate)
        {
            if (Settings.Profile != item.Profile) throw new InvalidOperationException();
            var known = Captures(item.Profile).SingleOrDefault(c => c.Hash == item.Hash);
            if (known != null) RemoveCapture(known);
        }
    }
    void RemoveCapture(CaptureItem item)
    {
        if (item.Protected) throw new InvalidDataException("검토 중이거나 보관한 화면은 삭제할 수 없습니다.");
        if (CapturePath(item) is { } path)
        {
            if (Original(item) == null) throw new InvalidDataException("원본이 변경되어 정리할 수 없습니다. 폴더를 확인해 주세요.");
            File.Delete(path);
        }
        Exec("DELETE FROM captures WHERE profile=$0 AND hash=$1",item.Profile,item.Hash);
    }
    public CleanupPlan PreviewLimit(int profile,int mb)
    {
        if (mb is < 500 or > 10000) throw new ArgumentOutOfRangeException(nameof(mb));
        return CleanupPlan.For(profile,Captures(profile),mb * 1_000_000L);
    }
    public void ApplyLimit(CleanupPlan request)
    {
        lock (gate)
        {
            if (Settings.Profile != request.Profile) throw new InvalidOperationException();
            int mb = checked((int)(request.Limit / 1_000_000));
            var current = PreviewLimit(request.Profile,mb);
            if (!current.Possible || !current.Remove.Select(i => (i.Hash,i.Length)).SequenceEqual(request.Remove.Select(i => (i.Hash,i.Length))))
                throw new InvalidDataException("보관 중인 캡처가 바뀌었습니다. 용량을 다시 확인해 주세요.");
            foreach (var item in current.Remove) RemoveCapture(item);
            Settings = Settings with { LimitMb = mb };
        }
    }

    // Image I/O is deliberately after the durable play transaction. A full disk must
    // not turn a completed play into a lost result or a second upload.
    public string? Attach(Play p)
    {
        string? error = null;
        foreach (var image in new[] { p.Picture,p.Summary }.OfType<ImageProof>())
        {
            try { AttachOne(p,image); }
            catch (InvalidDataException e) { error = e.Message; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                error = "기록을 저장했지만 화면은 보관하지 못했습니다. 저장 공간과 폴더 권한을 확인해 주세요.";
            }
        }
        return error;
    }
    void AttachOne(Play p, ImageProof image)
    {
        string hash = Convert.ToHexString(SHA256.HashData(image.Bytes));
        lock (gate)
        {
            if (Get(p.Id)?.Play.Profile != p.Profile) return;
            string dir = EnsureFolder(p.Profile);
            var files = Captures(p.Profile);
            var existing = files.Find(c => c.Hash == hash);
            if (existing == null || existing.Length == 0)
            {
                long limit = Profile(p.Profile).LimitMb * 1_000_000L;
                var cleanup = CleanupPlan.For(p.Profile,files,limit - image.Bytes.LongLength);
                if (!cleanup.Possible) throw new InvalidDataException("캡처 용량이 부족합니다. 검토를 마치거나 최대 저장 용량을 늘려 주세요.");
                string filename = existing?.File ?? FileName(image.At,hash);
                if (existing != null && existing.File != FileName(existing.At,hash)) throw new InvalidDataException("원본 경로를 확인해 주세요.");
                string target = Path.Combine(dir,filename);
                string tmp = Path.Combine(dir,Guid.NewGuid().ToString("N") + ".part");
                try
                {
                    using (var stream = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        stream.Write(image.Bytes);
                    if (File.Exists(target)) throw new IOException();
                    foreach (var old in cleanup.Remove) RemoveCapture(old);
                    File.Move(tmp,target);
                    Exec("INSERT OR IGNORE INTO captures(hash,profile,file,ts,kind) VALUES($0,$1,$2,$3,$4)",hash,p.Profile,filename,image.At,image.Kind);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
            else if (Original(existing) == null) throw new InvalidDataException("기존 캡처가 변경되어 연결할 수 없습니다.");
            Exec("INSERT OR IGNORE INTO links VALUES($0,$1,$2)",p.Profile,hash,p.Id);
        }
    }
}
