using System.Net;
using System.Text;
using System.Text.Json;
using VTrack.Storage;

namespace VTrack.Archive;

internal sealed class ApiFailure(string message, bool transient = false, bool auth = false, int delay = 0, int status = 0) : Exception(message)
{
    internal bool Retry => transient;
    internal bool Auth => auth;
    internal int Delay => delay;
    internal int Status => status;
}
internal record Response(bool Success, bool? Update);
internal record ScoreRequest(string Name, int Button, string Pattern, string Judge, decimal Score, int MaxCombo, string? Composer)
{
    internal static ScoreRequest From(Play p, Catalog db)
    {
        if (!p.Complete(db)) throw new InvalidDataException("필수 기록이 누락되었습니다.");
        var s = db.Get(p.Title)!;
        string pattern = p.Pattern switch { "NM" => "NORMAL", "HD" => "HARD", "MX" => "MAXIMUM", "SC" => "SC", _ => throw new InvalidDataException() };
        return new(s.Name, p.Button!.Value, pattern, p.Judge!, p.Rate!.Value / 100m, p.Mc == true ? 1 : 0, db.Ambiguous(s) ? s.Composer : null);
    }
}

internal sealed class Api : IDisposable
{
    readonly HttpClient http;
    readonly SemaphoreSlim serial = new(1);
    public Api(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
        {
            BaseAddress = new Uri("https://v-archive.net/"),
            Timeout = TimeSpan.FromSeconds(14),
            MaxResponseContentBufferSize = 12 * 1024 * 1024
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"VTrack/{AppUpdates.Version}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }
    public async Task<byte[]> Jacket(int title, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(title);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"s3/images/jackets/{title}.jpg");
        req.Headers.Accept.ParseAdd("image/jpeg");
        await serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var response = await http.SendAsync(req, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType != "image/jpeg" || response.Content.Headers.ContentLength > 512 * 1024)
                throw new InvalidDataException("재킷 응답 형식 오류");
            return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        }
        finally { serial.Release(); }
    }
    async Task<string> Send(string path, CancellationToken ct, string? header = null, string? body = null)
    {
        using var req = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
        if (header != null) req.Headers.Add("Authorization", header);
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        await serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var response = await http.SendAsync(req, ct).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                int status = (int)response.StatusCode, code = 0;
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("errorCode", out var c) && c.ValueKind == JsonValueKind.Number) c.TryGetInt32(out code);
                }
                catch (JsonException) { }
                string desc = code switch
                {
                    101 => "닉네임을 찾을 수 없습니다.",
                    201 => "곡을 찾을 수 없습니다.",
                    202 => "동명곡을 구분할 수 없습니다.",
                    211 => "등록되지 않은 패턴입니다.",
                    900 => "입력값을 확인해 주세요.",
                    _ => status switch { 401 or 403 => "인증키를 다시 연결해 주세요.", 429 => "서버 요청 제한", _ => $"V-ARCHIVE 응답 오류 ({status})" }
                };
                throw new ApiFailure(desc, status is 408 or 429 or >= 500, status is 401 or 403,
                    (int)Math.Clamp(Math.Ceiling(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)?.TotalSeconds ?? 0),0,86400),status);
            }
            return json;
        }
        finally { serial.Release(); }
    }
    public async Task<(string Json, Catalog Songs)> Songs(CancellationToken ct)
    {
        var json = await Send("db/v2/songs.json", ct);
        var songs = Format.Decode<Song[]>(json);
        if (songs.Length < 100 || songs.Any(s => s.Title < 0 || string.IsNullOrWhiteSpace(s.Name) || s.Patterns == null || s.Composer == null))
            throw new InvalidDataException("곡 데이터 검증 실패");
        return (json, new Catalog(songs));
    }
    public async Task<Pack[]> Packs(CancellationToken ct)
    {
        var packs = Format.Decode<Pack[]>(await Send("db/dlcs.json",ct));
        if (packs.Length < 10 || packs.Any(p => string.IsNullOrWhiteSpace(p.DlcCode) || string.IsNullOrWhiteSpace(p.DlcName)) ||
            packs.DistinctBy(p => p.DlcCode).Count() != packs.Length) throw new InvalidDataException("DLC 목록을 확인할 수 없습니다.");
        return packs;
    }
    public async Task<RemoteSet> Get(string nick, int button, CancellationToken ct, int? expected = null, int? title = null, long? since = null)
    {
        if (string.IsNullOrWhiteSpace(nick) || nick is "." or ".." || nick.Length > 80 || !Format.Buttons.Contains(button)) throw new ApiFailure("닉네임이나 버튼을 확인해 주세요.");
        string path = $"api/v2/archive/{Uri.EscapeDataString(nick)}/button/{button}";
        if (title.HasValue) path += "?title=" + title.Value;
        else if (since.HasValue) path += "?since=" + Uri.EscapeDataString(DateTimeOffset.FromUnixTimeSeconds(since.Value).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
        var json = await Send(path, ct);
        var set = Format.Decode<RemoteSet>(json);
        if (!set.Success || set.UserNo <= 0 || set.Button != button || string.IsNullOrWhiteSpace(set.Nickname)
            || set.Records == null || set.Count != set.Records.Length) throw new ApiFailure("기록 응답 구조가 변경되었습니다.");
        if (expected != null && expected != set.UserNo) throw new ApiFailure("조회 계정과 등록 계정이 다릅니다.", auth: true);
        using var doc = JsonDocument.Parse(json);
        foreach (var element in doc.RootElement.GetProperty("records").EnumerateArray())
            if (!element.TryGetProperty("title", out _) || !element.TryGetProperty("score", out _) || !element.TryGetProperty("maxCombo", out _))
                throw new ApiFailure("불완전한 기록 응답입니다.");
        if (set.Records.Any(r => r.Title < 0 || r.Score is < 0 or > 100 || !Format.Patterns.Contains(r.Pattern) || r.Judge is not (null or "NM" or "HD" or "MX")
            || (title != null && r.Title != title)) || set.Records.DistinctBy(r => (r.Title, r.Pattern, r.Judge ?? "NM")).Count() != set.Count)
            throw new ApiFailure("패턴 또는 판정별 기록을 구분할 수 없습니다.");
        return set;
    }
    public async Task<Response> Post(int user, string token, ScoreRequest score, CancellationToken ct)
    {
        if (!Vault.Valid(token) || user <= 0) throw new ApiFailure("인증키 확인 필요", auth: true);
        var json = await Send($"client/open/{user}/score", ct, token, Format.Encode(score));
        var result = Format.Decode<Response>(json);
        if (!result.Success || result.Update == null) throw new ApiFailure("등록 결과 확인 필요");
        return result;
    }
    public void Dispose() { http.Dispose(); serial.Dispose(); }
}
