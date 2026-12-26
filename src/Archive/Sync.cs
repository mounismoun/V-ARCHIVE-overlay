using VTrack.Storage;

namespace VTrack.Archive;

internal record SyncResult(string Nick, int[] Failed, string? Message);

internal sealed class Sync(Store store, Api api, Vault vault)
{
    long pauseUntil;
    public event Action<string>? StatusChanged;
    internal static string SafeError(Exception e) => e switch
    {
        ApiFailure or InvalidDataException => e.Message,
        OperationCanceledException => "요청 시간이 초과되었습니다. 잠시 후 다시 시도해 주세요.",
        HttpRequestException => "네트워크 연결을 확인해 주세요.",
        System.Text.Json.JsonException => "V-ARCHIVE 응답 형식을 확인할 수 없습니다.",
        UnauthorizedAccessException or IOException => "파일을 여는 데 실패했습니다. 위치와 권한을 확인해 주세요.",
        _ => "처리를 완료하지 못했습니다. 잠시 후 다시 시도해 주세요."
    };
    public async Task<Preferences> Connect(string nickname, (int Id, string Token) account, CancellationToken ct)
    {
        if (!Vault.Valid(account.Token) || account.Id <= 0) throw new InvalidDataException("account.txt 형식을 확인해 주세요.");
        RemoteSet? first = null;
        foreach (int b in Format.Buttons)
        {
            try { first = await api.Get(nickname.Trim(),b,ct,account.Id); break; }
            catch (ApiFailure e) when (e is { Auth: false, Status: not 429 } && b != Format.Buttons[^1]) { }
        }
        if (first == null) throw new InvalidDataException("닉네임과 인증 파일을 확인해 주세요.");
        ct.ThrowIfCancellationRequested();
        vault.Put(first.UserNo,account.Token);
        store.Merge(first);
        var cfg = store.Profile(first.UserNo) with { Nick = first.Nickname, UserNo = first.UserNo };
        store.Activate(cfg);
        return cfg;
    }

    public async Task<SyncResult> Refresh(Preferences p, bool full, CancellationToken ct, IReadOnlyCollection<int>? only = null)
    {
        if (p.Profile == 0) return new("",[],null);
        var failed = new List<int>();
        string nick = p.Nick;
        string? error = null;
        foreach (int button in Format.Buttons.Where(b => only == null || only.Contains(b)))
        {
            var last = store.Synced(p.Profile,button);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (pauseUntil > now) { failed.Add(button); continue; }
            bool incremental = !full && last != null && now - last.LastFull is >= 0 and < 86400;
            try
            {
                var set = await api.Get(nick,button,ct,p.Profile,since: incremental ? last!.LastSync - 90 : null);
                store.Merge(set,incremental:incremental,started:now);
                nick = set.Nickname;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                failed.Add(button);
                error = SafeError(e);
                if (e is ApiFailure { Auth: true }) { store.HaltUploads(p.Profile,error); break; }
                if (e is ApiFailure { Status: 429 } limit) pauseUntil = now + Math.Max(15,limit.Delay);
            }
        }
        return new(nick,failed.ToArray(),error);
    }
    // A score and MC are a single submitted play. Never construct a synthetic best pair.
    public static bool NeedsConfirmation(Play p, Best? b) => b != null &&
        (p.Mc == true && !b.Mc && p.Rate < b.Rate || p.Mc == false && b.Mc && p.Rate > b.Rate);

    public async Task<bool> ProcessOne(Preferences config, Catalog db, CancellationToken ct)
    {
        if (pauseUntil > DateTimeOffset.UtcNow.ToUnixTimeSeconds() || store.Take(config.Profile) is not { } job) return false;
        var p = job.Row.Play;
        bool attempted = job.Uncertain, sending = false;
        void Finish(string state,string msg,int? delay = null,bool rejected = false) => store.Finish(p.Id,state,msg,delay,rejected);
        try
        {
            StatusChanged?.Invoke(p.Id);
            // An already verified play belongs to its original profile even after a Steam rename.
            if (!p.Complete(db) || !p.CanAuto(config with { GameNick = p.Player }))
            {
                Finish(States.Manual,"완주 또는 본인 확인이 필요합니다."); return true;
            }
            if (vault.Load(p.Profile) is not string key) throw new ApiFailure("인증 파일을 다시 선택해 주세요.",auth:true);
            var set = await api.Get(config.Nick,p.Button!.Value,ct,p.Profile,p.Title);
            store.Merge(set,p.Title);
            if (attempted)
            {
                bool visible = set.Records.Any(r => (r.Judge ?? "NM") == p.Judge && r.Pattern == p.Pattern && r.Score * 100 == p.Rate && r.MaxCombo == p.Mc);
                Finish(States.Manual,visible ? "서버에 같은 성적이 있습니다. 갱신 응답이 없어 중복 전송을 생략했습니다."
                    : "등록 응답을 받지 못했습니다. V-ARCHIVE에서 확인해 주세요.");
                return true;
            }
            if (NeedsConfirmation(p,store.Remote(p)))
            {
                Finish(States.Manual,"정확도와 MAX COMBO 중 한쪽이 낮아 기존 성적 보존을 위해 등록을 보류했습니다.");
                return true;
            }
            if (store.Settings.Profile != p.Profile)
            {
                Finish(States.Pending,"원래 계정에 연결되면 전송합니다.",0); return true;
            }
            ct.ThrowIfCancellationRequested();
            var payload = ScoreRequest.From(p,db);
            store.MarkPost(p.Id);
            attempted = sending = true;
            var response = await api.Post(p.Profile,key,payload,ct);
            bool updated = response.Update == true;
            store.Finish(p.Id,updated ? States.Posted : States.Unchanged,updated ?
                "V-ARCHIVE에 새 최고 기록을 등록했습니다." : "V-ARCHIVE에서 기존 기록을 유지했습니다.",accepted:updated ? p : null);
        }
        catch (Exception e)
        {
            string error = SafeError(e);
            int delay = Math.Max((e as ApiFailure)?.Delay ?? 0, Math.Min(900,15 << Math.Min(job.Row.Attempts,6)));
            if (e is ApiFailure { Auth: true })
                store.HaltUploads(p.Profile,error,sending ? p.Id : null);
            else if (e is ApiFailure { Status: 429 })
            {
                pauseUntil = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + delay;
                Finish(job.Uncertain ? States.Checking : States.Pending,error,delay,rejected:sending);
            }
            else if (sending && e is ApiFailure { Status: >= 400 and < 500 and not 408 })
                Finish(States.Error,error);
            else if (attempted)
            {
                if (!sending && job.Row.Attempts >= 5) Finish(States.Manual,"등록 응답을 받지 못했습니다. V-ARCHIVE에서 확인해 주세요.");
                else Finish(States.Checking,"서버 반영 여부를 다시 조회합니다.",delay);
            }
            else if (e is OperationCanceledException or HttpRequestException or ApiFailure { Retry: true })
                Finish(States.Pending,error,delay);
            else Finish(States.Error,error);
        }
        finally { StatusChanged?.Invoke(p.Id); }
        return true;
    }
}
