using VTrack.Storage;
namespace VTrack.Archive;

internal sealed class Sync(Store store, Api api, IVault vault)
{
    internal static string SafeError(Exception e) => e switch
    {
        ApiFailure or InvalidDataException => e.Message,
        OperationCanceledException => "요청 시간이 초과되었거나 취소됐습니다.",
        HttpRequestException => "네트워크 연결을 확인해 주세요.",
        System.Text.Json.JsonException => "응답 형식을 확인할 수 없습니다.",
        _ => "처리 중 오류가 발생했습니다. (" + e.GetType().Name + ")"
    };
    public async Task<Preferences> Connect(Preferences config, string? readToken, CancellationToken ct)
    {
        string nick = config.Nick.Trim();
        int? user = null;
        if (!string.IsNullOrWhiteSpace(readToken))
        {
            var account = await api.Identify(readToken, ct);
            nick = account.Nickname; user = account.UserNo;
        }
        var first = await api.Get(nick, config.Buttons.First(), ct, user);
        store.Merge(first);
        if (!string.IsNullOrWhiteSpace(readToken)) vault.Put(first.UserNo, readToken, true);
        return config with { Nick = first.Nickname, UserNo = first.UserNo, AutoUpload = config.Profile == first.UserNo && config.AutoUpload, AutoOpen = config.Profile == first.UserNo && config.AutoOpen };
    }
    public async Task<string> Refresh(Preferences p, bool full, CancellationToken ct, int? skip = null)
    {
        if (p.UserNo == null) return p.Nick;
        string nick = p.Nick;
        if (vault.Load(p.Profile, true) is string read)
        {
            var a = await api.Identify(read, ct);
            if (a.UserNo != p.Profile) throw new ApiFailure("조회 토큰 계정 불일치", auth: true);
            nick = a.Nickname;
        }
        foreach (int button in p.Buttons.Where(b => b != skip))
        {
            var last = store.Synced(p.Profile, button);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool incremental = !full && last != null && now - last.LastFull is >= 0 and < 86400;
            var set = await api.Get(nick, button, ct, p.Profile, since: incremental ? last!.LastSync - 90 : null);
            store.Merge(set, incremental: incremental, started: now);
            nick = set.Nickname;
        }
        return nick;
    }
    public static bool Improved(Play p, Best? b) => b == null || p.Rate > b.Rate || p.Mc == true && !b.Mc;
    public static bool NeedsConfirmation(Play p, Best? b) => b != null && (p.Mc == true && !b.Mc && p.Rate <= b.Rate || p.Mc == false && b.Mc && p.Rate > b.Rate);
    public async Task<Best?> Lookup(Play p, string nickname, CancellationToken ct)
    {
        if (p.Judge != "NM") return null;
        var batch = await api.Get(nickname, p.Button!.Value, ct, p.Profile, p.Title);
        store.Merge(batch, p.Title);
        return store.Remote(p);
    }
    public async Task<bool> ProcessOne(Preferences config, Catalog db, CancellationToken ct)
    {
        if (config.Profile == 0 || store.Take(config.Profile, config.AutoUpload) is not { } job) return false;
        var p = job.Row.Play;
        void Finish(string state, string msg, int? delay = null) => store.Finish(p.Id, state, msg, delay);
        bool attempted = job.Uncertain;
        try
        {
            if (!p.Complete(db) || p.Profile != config.Profile || (!job.Approved && !p.CanAuto(config)))
            {
                Finish(States.Manual, "전송 전 기록을 확인해 주세요."); return true;
            }
            if (vault.Load(p.Profile) is not string key) throw new ApiFailure("계정 인증키가 없습니다.", auth: true);
            if (p.Judge == "NM")
            {
                var best = await Lookup(p, config.Nick, ct);
                if (!Improved(p, best))
                {
                    Finish(States.Unchanged, attempted ? "서버 반영 확인 · 재전송 생략" : "기존 기록이 같거나 높습니다."); return true;
                }
                if (!job.Approved && NeedsConfirmation(p, best))
                {
                    Finish(States.Manual, "정확도와 MC 중 하나만 갱신됩니다. 직접 확인하세요."); return true;
                }
            }
            else
            {
                if (attempted) { Finish(States.Manual, "판정별 전송 결과를 직접 확인하세요."); return true; }
                await api.Get(config.Nick, p.Button!.Value, ct, p.Profile, p.Title);
            }
            var current = store.Settings;
            if (current.Profile != p.Profile || (!job.Approved && (!current.AutoUpload || !p.CanAuto(current) || !current.Buttons.Contains(p.Button!.Value))))
            {
                Finish(States.Local, "계정 또는 전송 설정 변경"); return true;
            }
            ct.ThrowIfCancellationRequested();
            var payload = ScoreRequest.From(p, db);
            store.MarkPost(p.Id);
            attempted = true;
            var response = await api.Post(p.Profile, key, payload, ct);
            bool changed = response.Update == true;
            if (p.Judge == "NM")
            {
                var after = await Lookup(p, config.Nick, ct);
                if (after == null || Improved(p, after))
                {
                    Finish(States.Manual, "서버 응답과 조회값이 다릅니다. 확인해 주세요."); return true;
                }
            }
            Finish(changed ? States.Posted : States.Unchanged, changed ? "V-ARCHIVE 갱신" : "서버 기존 기록 유지");
        }
        catch (Exception e)
        {
            var error = SafeError(e);
            if (e is ApiFailure { Auth: true })
            {
                store.HaltUploads(p.Profile, error);
            }
            else if (attempted && p.Judge != "NM") Finish(States.Manual, "특수 판정 전송 결과 확인 필요");
            else if ((e is OperationCanceledException or HttpRequestException or ApiFailure { Retry: true }) && job.Row.Attempts < 5)
            {
                int backoff = Math.Max((e as ApiFailure)?.Delay ?? 0, 15 << job.Row.Attempts);
                Finish(attempted ? States.Recheck : States.Pending, error, backoff);
            }
            else Finish(States.Error, error);
        }
        return true;
    }
}
