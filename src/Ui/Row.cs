using System.Windows.Media.Imaging;
using VTrack.Storage;
namespace VTrack.Ui;

internal sealed class Row(LedgerRow item,Catalog catalog)
{
    public LedgerRow Item => item;
    public Play Play => item.Play;
    public Song? Song { get; } = catalog.Get(item.Play.Title);
    public BitmapSource? Jacket => catalog.Jackets?.Image(Play.Title);
    public DateTimeOffset Date { get; } = DateTimeOffset.FromUnixTimeMilliseconds(item.Play.At).ToLocalTime();
    public string When => Date.ToString(Date.Year == DateTime.Now.Year ? "MM.dd   HH:mm" : "yy.MM.dd  HH:mm");
    public string Name => Song?.Name ?? (string.IsNullOrWhiteSpace(Play.Name) ? "곡 미확인" : Play.Name);
    public string Author => Song?.Composer ?? "";
    public bool MatchesAlias(string key) => catalog.MatchesAlias(Play.Title,key);
    public string Dlc => Song?.PackName ?? "";
    public string Info => $"{Name}\n{Author}  ·  {Dlc}\n{Play.Mode}  ·  {FullChart}";
    public int? Level => Song?.ChartAt(Play.Button,Play.Pattern)?.Level;
    public string Chart => $"{Play.Button?.ToString() ?? "?"}B    {Play.Pattern ?? "?"} {Level}";
    public string Judge => Play.Judge == null ? "판정 미확인" : Format.Judge(Play.Judge) + " 판정";
    public string FullChart => $"{Chart}   ·   {Judge}";
    public string Status => item.Status;
    public string Note => item.Note;
    public string Rate => Format.Rate(Play.Rate);
    public string Change => Play.Prior == null ? "—" : Format.Delta(Play.Rate - Play.Prior);
    public string DeltaComment => Play.Prior == null ? "비교 기록 없음" :
        $"{(Play.RemoteBasis ? "V-ARCHIVE" : "로컬")} 최고 {Format.Rate(Play.Prior)}" +
        (Play.Mc == true && Play.PriorMc == false ? " · 첫 MAX COMBO" : "");
    public string Combo => Play.Combo;
    public string Mode => Play.Mode + (Play.Reviewed ? " · 수동 확인" : "");
    public string Key => $"{Play.Title}/{Play.Button}/{Play.Pattern}/{Play.Judge}";
    public override string ToString() => $"{Name}    {FullChart}";
}

internal record Criteria(int Period = 0, string Search = "", int? Button = null, string? Pattern = null,
    string? Dlc = null,int? Level = null,string? Judge = null,string? Mode = null,string? Status = null,int? Title = null)
{
    public static long Start(int period,DateTimeOffset now)
    {
        if (period == 3) return now.AddDays(-7).ToUnixTimeMilliseconds();
        if (period == 4) return now.AddHours(-24).ToUnixTimeMilliseconds();
        var local = now.LocalDateTime;
        return period switch
        {
            1 => new DateTimeOffset(local.AddYears(-1)).ToUnixTimeMilliseconds(),
            2 => new DateTimeOffset(local.AddMonths(-1)).ToUnixTimeMilliseconds(),
            _ => long.MinValue
        };
    }
    public bool Accept(Row r,long start)
    {
        var p = r.Play;
        if (p.At < start || Button != null && p.Button != Button || Pattern != null && p.Pattern != Pattern ||
            Dlc != null && r.Dlc != Dlc || Level != null && r.Level != Level || Judge != null && p.Judge != Judge ||
            Mode != null && p.Category != Mode || Status != null && r.Status != Status || Title != null && p.Title != Title) return false;
        if (Search.Length == 0) return true;
        string q = Catalog.Key(Search);
        return q.Length > 0 && (Catalog.Key(r.Name).Contains(q) || Catalog.Key(r.Author).Contains(q) || r.MatchesAlias(q)) ||
            r.Name.Contains(Search,StringComparison.OrdinalIgnoreCase) || r.Author.Contains(Search,StringComparison.OrdinalIgnoreCase) ||
            p.Title?.ToString() == Search;
    }
    public IEnumerable<Row> Apply(IEnumerable<Row> source,DateTimeOffset now)
    {
        long start = Start(Period,now);
        return source.Where(r => Accept(r,start));
    }
}
