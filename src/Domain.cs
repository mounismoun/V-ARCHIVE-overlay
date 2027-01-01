using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
namespace VTrack;

internal static class Format
{
    public static readonly int[] Buttons = [4, 5, 6, 8];
    public static readonly string[] Patterns = ["NM", "HD", "MX", "SC"];
    public static readonly string[] Judges = ["NM", "HD", "MX"];
    public static string Judge(string? j) => j switch { "NM" => "일반", "HD" => "하드", "MX" => "맥스", _ => "판정 미확인" };
    public static string Rate(int? v) => v.HasValue ? (v / 100m)?.ToString("F2", CultureInfo.InvariantCulture) + "%" : "—";
    public static string Delta(int? v) => v.HasValue ? (v / 100m)?.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%p" : "—";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
    public static T Decode<T>(string json) => JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidDataException("빈 데이터입니다.");
}

internal record Chart(int Level, string? FloorName);
internal record Pack(string DlcCode, string DlcName);
internal record Song(int Title, string Name, string Composer, string DlcCode, Dictionary<string, Dictionary<string, Chart>> Patterns)
{
    [JsonIgnore] public string PackName { get; init; } = DlcCode;
    [JsonIgnore] public string Display => $"{Name}  ·  {Composer}  [{PackName}]";
    public Chart? ChartAt(int? button, string? pattern) => Patterns.GetValueOrDefault($"{button}B")?.GetValueOrDefault(pattern ?? "");
    public override string ToString() => Display;
}

internal sealed class Catalog
{
    public readonly Song[] Songs;
    private readonly Dictionary<int, Song> ids;
    private readonly Dictionary<string, Song[]> names;
    // Verified in-game titles only. Keep aliases out of fuzzy matching and archive requests.
    private static readonly (int Title, string ArchiveName, string GameName)[] titleAliases =
    [
        (657, "Cata (feat. NC.A)", "Cata (feat. 앤씨아)")
    ];
    private readonly Dictionary<string, Song> aliases;
    private readonly ILookup<int, string> aliasKeys;
    readonly ILookup<string, (string Key, Song Song)> printedTitles;
    public static string Bundled => Path.Combine(AppContext.BaseDirectory, "Data", "songs.json");
    public static Catalog Load(string? file = null) => new(Format.Decode<Song[]>(File.ReadAllText(file ?? Bundled)));
    public Storage.JacketCache? Jackets { get; }
    static readonly Lazy<Pack[]> packs = new(() =>
    {
        var file = Path.Combine(AppContext.BaseDirectory,"Data","dlcs.json");
        return File.Exists(file) ? Format.Decode<Pack[]>(File.ReadAllText(file)) : [];
    });
    public Catalog(IEnumerable<Song> songs, Storage.JacketCache? jackets = null, Pack[]? overrides = null)
    {
        Jackets = jackets;
        var labels = (overrides ?? packs.Value).ToDictionary(p => p.DlcCode,p => p.DlcName);
        Songs = songs.Select(s => labels.TryGetValue(s.DlcCode,out var pack) ? s with { PackName = pack } : s).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        ids = Songs.ToDictionary(s => s.Title);
        names = Songs.GroupBy(s => Key(s.Name)).ToDictionary(g => g.Key, g => g.ToArray());
        // A catalog refresh may add a real title with the same key or replace a song.
        aliases = titleAliases
            .Where(a => ids.TryGetValue(a.Title, out var song) && Key(song.Name) == Key(a.ArchiveName))
            .GroupBy(a => Key(a.GameName))
            .Where(g => g.Key.Length > 0 && !names.ContainsKey(g.Key) && g.Count() == 1)
            .ToDictionary(g => g.Key, g => ids[g.Single().Title]);
        aliasKeys = aliases.ToLookup(pair => pair.Value.Title, pair => pair.Key);
        // OCR alternatives are never exact matches for search, uploads or jacket-free reads.
        printedTitles = Songs.SelectMany(song => PrintedTitle.Keys(song.Name)
                .Append(Key(song.Name)).Concat(aliasKeys[song.Title]).Select(key => (Key:key, Song:song)))
            .Where(x => x.Key.Length is >= 2 and <= 110)
            .ToLookup(x => PrintedTitle.Shape(x.Key));
    }
    public Song? Get(int? id) => id.HasValue ? ids.GetValueOrDefault(id.Value) : null;
    public static string Key(string value) => new(value.Normalize(NormalizationForm.FormKC).ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
    internal bool IsKnownTitle(string text)
    {
        var key = Key(text);
        return names.ContainsKey(key) || aliases.ContainsKey(key);
    }
    internal Song? PrintedCandidate(string text)
    {
        var key = Key(text);
        if (key.Length is < 2 or > 110 || names.ContainsKey(key) || aliases.ContainsKey(key)) return null;
        Song? match = null;
        foreach (var entry in printedTitles[PrintedTitle.Shape(key)])
        {
            if (!PrintedTitle.Compatible(entry.Key,key)) continue;
            if (match != null && match.Title != entry.Song.Title) return null;
            match = entry.Song;
        }
        return match;
    }
    public bool Ambiguous(Song song) => names[Key(song.Name)].Length > 1;
    internal bool MatchesAlias(int? title, string key) =>
        title is int id && aliasKeys.Contains(id) && aliasKeys[id].Any(alias => alias.Contains(key));
    public IEnumerable<Song> Search(string query)
    {
        string key = Key(query);
        return Songs.Where(s => Key(s.Name).Contains(key) || Key(s.Composer).Contains(key) || MatchesAlias(s.Title,key) || s.Title.ToString() == query)
                    .OrderByDescending(s => Key(s.Name) == key).ThenByDescending(s => Key(s.Name).StartsWith(key));
    }

    // Fuzzy candidates are useful for review, but only an unambiguous exact match can be trusted.
    public (Song? Song, bool Exact) Resolve(string name, string composer = "")
    {
        var key = Key(name);
        if (key.Length == 0) return (null, false);
        if (names.TryGetValue(key, out var exact))
        {
            if (exact.Length == 1) return (exact[0], true);
            var filtered = exact.Where(s => Key(s.Composer) == Key(composer)).ToArray();
            return filtered.Length == 1 ? (filtered[0], true) : (null, false);
        }
        if (aliases.TryGetValue(key, out var alias)) return (alias, true);
        if (key.Length < 4 || key.Length > 110) return (null, false);
        var max = Math.Max(1, key.Length / 4);
        var possible = names.Where(p => p.Value.Length == 1 && Math.Abs(p.Key.Length - key.Length) <= max)
            .Select(p => (Song: p.Value[0], Diff: Distance(key, p.Key))).Where(p => p.Diff <= max)
            .OrderBy(p => p.Diff).Take(2).ToArray();
        return possible.Length == 0 || (possible.Length > 1 && possible[0].Diff == possible[1].Diff)
            ? (null, false) : (possible[0].Song, false);
    }
    internal static int Distance(string a, string b)
    {
        Span<int> v = stackalloc int[b.Length + 1];
        for (int i = 0; i < v.Length; i++) v[i] = i;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = v[0]; v[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int tmp = v[j]; v[j] = Math.Min(prev + (a[i - 1] == b[j - 1] ? 0 : 1), 1 + Math.Min(tmp, v[j - 1])); prev = tmp;
            }
        }
        return v[^1];
    }
}
internal enum CaptureMode { Auto, Client, Windows }

internal record Preferences
{
    public string Nick { get; init; } = "";
    public int? UserNo { get; init; }
    public string GameNick { get; init; } = "";
    // Older versions only had manual entry. Keep any existing value pinned.
    public bool? AutoGameNick { get; init; }
    [JsonIgnore] public bool ReadProfile => AutoGameNick ?? string.IsNullOrWhiteSpace(GameNick);
    public Preferences WithProfileName(string name) =>
        !ReadProfile || string.IsNullOrWhiteSpace(name) || GameNick.Equals(name, StringComparison.OrdinalIgnoreCase)
        ? this : this with { GameNick = name, AutoGameNick = true, DetectedNick = name };
    public string DetectedNick { get; init; } = "";
    public string FixedNick { get; init; } = "";
    public Preferences PinName(string name)
    {
        var clean = name.Trim().Normalize();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length > 64 || clean.Any(char.IsControl))
            throw new ArgumentException("게임 닉네임을 확인해 주세요.");
        return this with { GameNick = clean, FixedNick = clean, DetectedNick = ReadProfile ? GameNick : DetectedNick, AutoGameNick = false };
    }
    public Preferences ReleaseName() => this with { GameNick = "", AutoGameNick = true };
    public int LimitMb { get; init; } = 2000;
    public int OverlaySeconds { get; init; } = 8;
    public int Gear { get; init; }
    public int Side { get; init; }
    public bool AvoidGear { get; init; }
    public bool SaveRewind { get; init; } = true;
    public bool ShowOverlay { get; init; } = true;
    public CaptureMode CaptureMode { get; init; }
    public int SelectionKey { get; init; } = 0x2D; // VK_INSERT
    public int SelectionModifiers { get; init; }
    public int Corner { get; init; } = 1;
    public int Scale { get; init; } = 100;
    public int Opacity { get; init; } = 92;
    [JsonIgnore] public int Profile => UserNo ?? 0;
}
internal record SideResult(string Nick, int? Rate, int? Breaks, int? Button = null, string? Pattern = null, int? Raw = null, bool? Mc = null);
internal record JacketHit(int Title, string Name, bool Agrees, bool Conflict);
internal record ImageProof(byte[] Bytes, long At, string Kind);
internal record Play
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public long At { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public int Profile { get; init; }
    public string Session { get; init; } = "";
    public int? Title { get; init; }
    public JacketHit? Jacket { get; init; }
    [JsonIgnore] public bool Conflict => Jacket?.Conflict == true;
    [JsonIgnore] public string SongCheck => Conflict ? $"곡명 {Name} (#{Title}) / 재킷 {Jacket!.Name} (#{Jacket.Title}) 불일치" :
        Jacket?.Agrees == true ? "곡명·재킷 일치" : Jacket != null ? "재킷 후보 · 곡명 확인 필요" : "";
    public string Name { get; init; } = "";
    public int? Button { get; init; }
    public string? Pattern { get; init; }
    public string? Judge { get; init; }
    public int? Rate { get; init; }
    public int? Breaks { get; init; }
    public bool? Mc { get; init; }
    public int? Raw { get; init; }
    public int Gear { get; init; }
    public int Side { get; init; }
    public int? Round { get; init; }
    public bool OpenMatch { get; init; }
    public bool MainPanel { get; init; }
    public string? MatchId { get; init; }
    public int Attempt { get; init; } = 1;
    public string MatchMode { get; init; } = "";
    public int? Lead { get; init; }
    public int Leader { get; init; }
    public bool ChartSeen { get; init; }
    [JsonIgnore] public bool ClippedRoundTitle { get; init; }
    [JsonIgnore] public bool ExactResultTitle { get; init; }
    public string? ChartDetail { get; init; }
    public bool Rewind { get; init; }
    public bool PositionVerified { get; init; }
    public bool IdentitySeen { get; init; }
    public bool ResultsMatched { get; init; }
    public string Player { get; init; } = "";
    public string? Evidence { get; init; }
    [JsonIgnore] public Capture.ResultTiming? Timing { get; init; }
    [JsonIgnore] public ImageProof? Picture { get; init; }
    [JsonIgnore] public ImageProof? Summary { get; init; }
    [JsonIgnore] public int LaneReading { get; init; }
    [JsonIgnore] public bool CleanGap { get; init; }
    [JsonIgnore] public bool AmbiguousSide { get; init; }
    [JsonIgnore] public bool JudgeClash { get; init; }
    [JsonIgnore] public bool BadgeTextSeen { get; init; }
    [JsonIgnore] public bool ValuesVerified { get; init; }
    [JsonIgnore] public bool OpenReady => OpenControls || ValuesVerified;
    [JsonIgnore] public bool OpenControls { get; init; }
    [JsonIgnore] public bool OpenPower { get; init; }
    [JsonIgnore] public bool OpenClippedMx { get; init; }
    [JsonIgnore] public bool Provisional { get; init; }
    [JsonIgnore] public bool Late { get; init; }
    [JsonIgnore] public bool ShortResult { get; init; }
    public SideResult? Left { get; init; }
    public SideResult? Right { get; init; }
    public bool Ended { get; init; }
    public bool Trusted { get; init; }
    public string Reason { get; init; } = "";
    public string Source { get; init; } = "live";
    public string? SourceId { get; init; }
    public int? Prior { get; init; }
    public bool? PriorMc { get; init; }
    public bool RemoteBasis { get; init; }
    public int StableReadings { get; init; }
    public bool AwaitingReveal { get; init; }
    public bool Reviewed { get; init; }
    public string? Preview { get; init; }
    [JsonIgnore] public bool Battle => OpenMatch || Round.HasValue || Left != null || Right != null;
    [JsonIgnore] public string Category => MatchMode == "team" ? "팀 매치" : OpenMatch ? "오픈 매치" : !Battle ? "프리스타일" :
        MatchMode switch { "ladder" => "래더", "vs" => "VS", _ => "대전" };
    [JsonIgnore] public string Mode => Round is int n ? $"{Category} R{n}" + (Attempt > 1 ? $" · 재경기 {Attempt - 1}" : "") : Category;
    [JsonIgnore] public bool HasReading => Battle
        ? (OpenMatch || Round is >= 1 and <= 9 || Round == null && Left != null && Right != null && Title != null) &&
            (Left?.Rate != null || Right?.Rate != null || Rate != null ||
            (Round != null && Title != null && Left?.Raw != null && Right?.Raw != null))
            && (Title != null || Button != null || Left?.Button != null || Right?.Button != null ||
                (Judge != null && Left?.Rate != null && Right?.Rate != null))
        : Rate != null && (Title != null || (Button != null && Pattern != null && Raw / 100 == Rate));
    public bool CanAuto(Preferences cfg) => Profile == cfg.Profile && Profile > 0 && Trusted && !Conflict && !AwaitingReveal &&
        (!Rewind || cfg.SaveRewind && !Battle && Mc == false && Raw > 0 && Raw / 100 == Rate && Breaks >= 0) &&
        (MatchMode != "team" || OpenMatch && Judge == "NM" && Raw > 0 && Rate > 0 && Breaks != null && Mc == (Breaks == 0)) &&
        Source == "live" && !Reviewed && Ended && Format.Judges.Contains(Judge) &&
        (!Battle || (Side is 1 or 2 && IdentitySeen && (OpenMatch && PositionVerified || !string.IsNullOrWhiteSpace(Player)) &&
            string.Equals(Player.Trim().Normalize(), cfg.GameNick.Trim().Normalize(), StringComparison.OrdinalIgnoreCase) &&
            (OpenMatch ? Raw.HasValue && Raw / 100 == Rate : ResultsMatched && MatchId != null && MatchMode is "vs" or "ladder")));
    [JsonIgnore] public string ChartLabel => $"{Button?.ToString() ?? "?"}B  {Pattern ?? "?"}  ·  {Format.Judge(Judge)}";
    [JsonIgnore] public string Combo => Rewind ? $"리와인드 · BREAK {Breaks}" : Rate == 10000 && Mc == true ? "PERFECT PLAY" : Mc == true ? "MAX COMBO" : Breaks.HasValue ? $"BREAK {Breaks}" : Mc == false ? "CLEAR" : "미확인";
    [JsonIgnore] public bool Improved => Rate != null && (Prior == null || Rate > Prior || Mc == true && PriorMc == false);
    [JsonIgnore] public string Change => Rate == null ? "—" : Prior == null ? "비교 기록 없음" : Rate > Prior ? Format.Delta(Rate - Prior) : Mc == true && PriorMc == false ? "첫 MC" : Format.Delta(Rate - Prior);
    [JsonIgnore] public string Fingerprint => $"{Title}/{Button}/{Pattern}/{Judge}/{Rate}/{Mc}/{Breaks}/{Rewind}/{Round}/{Side}/{Raw}/{Left?.Rate}/{Right?.Rate}/{Left?.Breaks}/{Right?.Breaks}";
    public bool Complete(Catalog db) => Ended && (!Battle || Side is 1 or 2 && (OpenMatch || Round is >= 1 and <= 9))
        && db.Get(Title)?.ChartAt(Button, Pattern) != null && Format.Buttons.Contains(Button ?? 0)
        && Format.Patterns.Contains(Pattern) && Format.Judges.Contains(Judge) && Rate is >= 0 and <= 10000 && Mc.HasValue
        && (Rate != 10000 || Mc == true) && !(Mc == true && Breaks > 0) && Breaks is not < 0;
}
internal record Best(int Rate, bool Mc);
internal record LedgerRow(Play Play, string Status, string Note, int Attempts = 0);
