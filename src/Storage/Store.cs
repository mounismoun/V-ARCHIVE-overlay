using Microsoft.Data.Sqlite;
namespace VTrack.Storage;

internal static class States
{
    public const string Review = "검토 필요", Local = "로컬 전용", Pending = "전송 대기", Checking = "확인 중",
        Posted = "갱신 완료", Unchanged = "미갱신", Manual = "확인 필요", Error = "전송 실패", Excluded = "제외";
}
internal record RemoteRecord(int Title, string Pattern, decimal Score, bool MaxCombo, DateTimeOffset? UpdatedAt, string? Judge = null);
internal record RemoteSet(bool Success, int UserNo, string Nickname, int Button, int Count, RemoteRecord[] Records);
internal record SyncInfo(long LastFull, long LastSync);

internal sealed partial class Store : IDisposable
{
    readonly SqliteConnection db;
    readonly object gate = new();
    public JacketCache Jackets { get; }
    public string Root { get; }
    public string? Backup { get; private set; }
    public Store(string folder)
    {
        Root = Path.GetFullPath(folder);
        Jackets = new JacketCache(Path.Combine(Root, "Jackets"));
        Directory.CreateDirectory(Root);
        var file = Path.Combine(Root, "vtrack.db");
        bool existing = File.Exists(file);
        db = Open(file);
        try
        {
            var version = Convert.ToInt32(Scalar("PRAGMA user_version"));
            if (version > 4) throw new InvalidDataException("더 새로운 버전의 VTrack에서 만든 DB입니다.");
            bool legacy = existing && version < 4 && Scalar("SELECT 1 FROM sqlite_master WHERE type='table' AND name='plays'") != null;
            if (legacy) Backup = BackupDatabase("before-0.4");
            Exec("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=3000;");
            using var tx = db.BeginTransaction();
            Exec("""
                CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY,v TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS accounts(profile INTEGER PRIMARY KEY, protected BLOB NOT NULL);
                CREATE TABLE IF NOT EXISTS records(
                   profile INTEGER, title INTEGER, button INTEGER, pattern TEXT, judge TEXT, rate INTEGER, mc INTEGER,
                   PRIMARY KEY(profile,title,button,pattern,judge));
                CREATE TABLE IF NOT EXISTS plays(
                   id TEXT PRIMARY KEY, profile INTEGER NOT NULL, ts INTEGER NOT NULL, session TEXT,
                   title INTEGER, button INTEGER, pattern TEXT, judge TEXT, rate INTEGER, mc INTEGER, data TEXT NOT NULL,
                   state TEXT NOT NULL,note TEXT NOT NULL DEFAULT '', sourceId TEXT, roundId TEXT,
                   UNIQUE(profile,sourceId), UNIQUE(profile,roundId));
                CREATE INDEX IF NOT EXISTS by_date ON plays(profile,ts DESC);
                CREATE INDEX IF NOT EXISTS by_chart ON plays(profile,title,button,pattern,judge);
                CREATE TABLE IF NOT EXISTS queue(
                   id TEXT PRIMARY KEY REFERENCES plays(id) ON DELETE CASCADE, attempts INTEGER NOT NULL DEFAULT 0,
                   due INTEGER NOT NULL DEFAULT 0, approved INTEGER NOT NULL DEFAULT 0, uncertain INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE IF NOT EXISTS captures(
                   hash TEXT, profile INTEGER, file TEXT NOT NULL, ts INTEGER, kind TEXT, pinned INTEGER NOT NULL DEFAULT 0,
                   PRIMARY KEY(profile,hash), UNIQUE(profile,file));
                CREATE TABLE IF NOT EXISTS links(
                   profile INTEGER, hash TEXT, id TEXT REFERENCES plays(id) ON DELETE CASCADE,
                   PRIMARY KEY(profile,hash,id), FOREIGN KEY(profile,hash) REFERENCES captures(profile,hash) ON DELETE CASCADE);
                CREATE INDEX IF NOT EXISTS by_game ON links(id);
                CREATE TABLE IF NOT EXISTS corrections(
                   id TEXT PRIMARY KEY REFERENCES plays(id) ON DELETE CASCADE, original TEXT NOT NULL, changed INTEGER NOT NULL);
                """);
            if (legacy)
            {
                // Legacy queue entries were governed by different review/consent rules.
                Exec("""
                    INSERT OR IGNORE INTO records SELECT profile,title,button,pattern,'NM',rate,mc FROM remote;
                    DROP TABLE remote;
                    UPDATE plays SET state='로컬 전용',note='이전 버전 대기 기록 · 자동 전송 제외'
                      WHERE id IN (SELECT id FROM queue) AND state!='검토 필요';
                    DELETE FROM queue;
                    UPDATE plays SET state=CASE state
                      WHEN '로컬 저장' THEN '로컬 전용' WHEN '갱신 확인' THEN '갱신 완료'
                      WHEN '기록 유지' THEN '로컬 전용' WHEN '전송 확인' THEN '확인 필요' WHEN '전송 중단' THEN '전송 실패'
                      WHEN '재조회' THEN '확인 필요' WHEN '확인 중' THEN '확인 필요' ELSE state END;
                    UPDATE plays SET roundId=roundId || '/1' WHERE roundId IS NOT NULL;
                    """);
                Settings = Settings;
            }
            Exec("""
                UPDATE plays SET state='전송 대기' WHERE state='확인 중'
                    AND id IN (SELECT id FROM queue WHERE uncertain=0);
                UPDATE queue SET due=0 WHERE due=9223372036854775807;
                PRAGMA user_version=4;
                """);
            tx.Commit();
        }
        catch { db.Dispose(); throw; }
    }
    static SqliteConnection Open(string file)
    {
        var link = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        link.Open();
        return link;
    }
    public string BackupDatabase(string tag = "backup")
    {
        lock (gate)
        {
            string dir = Directory.CreateDirectory(Path.Combine(Root,"Backups")).FullName;
            string dest = Path.Combine(dir, $"{tag}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
            using var target = Open(dest);
            db.BackupDatabase(target);
            using var check = target.CreateCommand();
            check.CommandText = "PRAGMA quick_check";
            if (!Equals(check.ExecuteScalar(),"ok")) throw new InvalidDataException("기록 백업을 검증하지 못했습니다.");
            return dest;
        }
    }
    SqliteCommand Cmd(string sql, params object?[] values)
    {
        var cmd = db.CreateCommand(); cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("$" + i, values[i] ?? DBNull.Value);
        return cmd;
    }
    void Exec(string sql, params object?[] values) { using var cmd = Cmd(sql, values); cmd.ExecuteNonQuery(); }
    object? Scalar(string sql, params object?[] values) { using var cmd = Cmd(sql, values); return cmd.ExecuteScalar(); }
    T? Read<T>(string key) where T : class => Scalar("SELECT v FROM meta WHERE k=$0", key) is string json ? Format.Decode<T>(json) : null;
    void Write<T>(string key, T v) => Exec("INSERT OR REPLACE INTO meta VALUES($0,$1)", key, Format.Encode(v));
    public Preferences Settings
    {
        get { lock (gate) return Read<Preferences>("prefs") ?? new(); }
        set
        {
            lock (gate)
            {
                var cfg = value with { LimitMb = Math.Clamp(value.LimitMb,500,10000), Scale = Math.Clamp(value.Scale,70,180),
                    Opacity = Math.Clamp(value.Opacity,45,100), OverlaySeconds = Math.Clamp(value.OverlaySeconds,3,15),
                    FixedNick = !value.ReadProfile ? value.GameNick : value.FixedNick };
                Write($"profile/{cfg.Profile}",cfg);
                Write("prefs", cfg);
            }
        }
    }
    public Preferences Profile(int id) { lock (gate) return Read<Preferences>($"profile/{id}") ?? new Preferences { UserNo = id }; }
    public bool RecordVersion(int profile,string version)
    {
        lock (gate)
        {
            string key = $"lastVersion/{profile}";
            string? last = Read<string>(key);
            if (last == version) return false;
            if (Version.TryParse(last,out var previous) && previous >= Version.Parse(version)) return false;
            Write(key,version);
            return true;
        }
    }
    public bool Dark
    {
        get { lock (gate) return Read<string>("theme") == "dark"; }
        set { lock (gate) Write("theme", value ? "dark" : "light"); }
    }
    public long LastSongs
    {
        get { lock (gate) return long.TryParse(Scalar("SELECT v FROM meta WHERE k='catalogTime'") as string, out long n) ? n : 0; }
        set { lock (gate) Write("catalogTime", value); }
    }
    public byte[]? ProtectedKey(int profile) { lock (gate) return Scalar("SELECT protected FROM accounts WHERE profile=$0",profile) as byte[]; }
    public void SaveKey(int profile, byte[] data)
    {
        lock (gate) Exec("INSERT OR REPLACE INTO accounts VALUES($0,$1)",profile,data);
    }
    public bool NeedsKey(int profile) { lock (gate) return Read<string>($"auth/{profile}") == "expired"; }
    public void Activate(Preferences config)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            Settings = config;
            Write($"auth/{config.Profile}", "ok");
            Exec("UPDATE plays SET state=$1,note='' WHERE profile=$0 AND state=$2 AND id IN (SELECT id FROM queue)", config.Profile, States.Pending, States.Error);
            tx.Commit();
        }
    }
    public void UpdatePacks(Pack[] data) { lock (gate) Write("packs",data); }
    public void UpdateSongs(string json) { lock (gate) Exec("INSERT OR REPLACE INTO meta VALUES('songs',$0)", json); }
    public Catalog Songs()
    {
        lock (gate)
        {
            try { if (Read<Song[]>("songs") is { } songs) return new Catalog(songs,Jackets,Read<Pack[]>("packs")); }
            catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException) { }
            return new Catalog(Catalog.Load().Songs, Jackets);
        }
    }
    public SyncInfo? Synced(int profile, int button) { lock (gate) return Read<SyncInfo>($"sync/{profile}/{button}"); }
    public int RemoteCount(int profile) { lock (gate) return Convert.ToInt32(Scalar("SELECT count(*) FROM records WHERE profile=$0", profile)); }
    public void Merge(RemoteSet batch, int? title = null, bool incremental = false, long? started = null)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            // The public API has no documented special-judge coverage. Never let a
            // default-judge response erase a previously confirmed HD/MX result.
            if (!incremental)
                Exec("DELETE FROM records WHERE profile=$0 AND button=$1 AND ($2 IS NULL OR title=$2) AND judge='NM'", batch.UserNo, batch.Button, title);
            foreach (var r in batch.Records)
                Exec("INSERT OR REPLACE INTO records VALUES($0,$1,$2,$3,$4,$5,$6)", batch.UserNo, r.Title,
                    batch.Button, r.Pattern, r.Judge ?? "NM", (int)decimal.Round(r.Score * 100), r.MaxCombo);
            if (!title.HasValue)
            {
                long t = started ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var key = $"sync/{batch.UserNo}/{batch.Button}";
                Write(key, new SyncInfo(incremental ? Read<SyncInfo>(key)?.LastFull ?? 0 : t, t));
            }
            tx.Commit();
        }
    }
    public Best? Remote(Play p)
    {
        if (!Format.Judges.Contains(p.Judge) || p.Profile == 0) return null;
        lock (gate)
        {
            using var cmd = Cmd("SELECT rate,mc FROM records WHERE profile=$0 AND title=$1 AND button=$2 AND pattern=$3 AND judge=$4", p.Profile,p.Title,p.Button,p.Pattern,p.Judge);
            using var r = cmd.ExecuteReader();
            return r.Read() ? new Best(r.GetInt32(0), r.GetBoolean(1)) : null;
        }
    }
    public Best? Local(Play p)
    {
        lock (gate)
        {
            using var cmd = Cmd("""
              SELECT MAX(rate),MAX(mc) FROM plays WHERE profile=$0 AND title=$1 AND button=$2 AND pattern=$3
                AND judge=$4 AND state NOT IN ($5,$6) AND id!=$7 AND ts<=$8 AND json_extract(data,'$.source')='live'
                AND json_extract(data,'$.trusted')=1 AND COALESCE(json_extract(data,'$.reviewed'),0)=0
              """, p.Profile,p.Title,p.Button,p.Pattern,p.Judge,States.Review,States.Excluded,p.Id,p.At);
            using var r = cmd.ExecuteReader();
            return r.Read() && !r.IsDBNull(0) ? new Best(r.GetInt32(0), r.GetBoolean(1)) : null;
        }
    }

    static LedgerRow ReadRow(SqliteDataReader r) => new(Format.Decode<Play>(r.GetString(0)), r.GetString(1), r.GetString(2), r.GetInt32(3));
    const string RowSql = "SELECT data,state,note,coalesce(q.attempts,0) FROM plays p LEFT JOIN queue q ON q.id=p.id ";
    public LedgerRow? Get(string id)
    {
        lock (gate)
        {
            using var cmd = Cmd(RowSql + "WHERE p.id=$0", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadRow(r) : null;
        }
    }
    public List<LedgerRow> Recent(int profile, bool review = false, string? session = null, int limit = -1)
    {
        lock (gate)
        {
            using var cmd = Cmd(RowSql + "WHERE profile=$0 AND state!='제외' AND (state=$1)=$2 AND ($3 IS NULL OR session=$3) ORDER BY ts DESC,p.id DESC LIMIT $4", profile, States.Review, review, session, limit);
            using var r = cmd.ExecuteReader();
            var list = new List<LedgerRow>();
            while (r.Read()) list.Add(ReadRow(r));
            return list;
        }
    }
    public bool HasSource(int profile, string source)
    {
        lock (gate) return Scalar("SELECT 1 FROM plays WHERE profile=$0 AND sourceId=$1", profile, source) != null;
    }
    public (int Total, int Review, int Pending) Counts(int user)
    {
        lock (gate)
        {
            using var cmd = Cmd("SELECT count(*),coalesce(sum(state=$1),0),count(q.id) FROM plays p LEFT JOIN queue q ON p.id=q.id WHERE profile=$0 AND state!='제외'", user, States.Review);
            using var r = cmd.ExecuteReader(); r.Read();
            int review = r.GetInt32(1); return (r.GetInt32(0) - review, review, r.GetInt32(2));
        }
    }
    // Persist a latch only while a Freestyle/Open Match result remains on screen.
    // A real visit to song selection or gameplay releases it, even for a perfect repeat.
    public void LeaveResult(int profile)
    {
        lock (gate) Exec("DELETE FROM meta WHERE k=$0", $"visible/{profile}");
    }

    // The play, a possible promotion from review, and the single upload job are atomic.
    public LedgerRow? Save(Play p, Catalog catalog, bool review, bool auto, bool replaceReview = false, bool visibleResult = false)
    {
        if (p.Rewind && !Settings.SaveRewind) return null;
        if (p.Conflict) { review = true; p = p with { Trusted = false, Reason = p.SongCheck }; }
        if (review && !p.HasReading) return null;
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            bool visible = visibleResult && !replaceReview && p.Source == "live" && p.Round == null && p.MatchId == null;
            string visibleKey = $"visible/{p.Profile}";
            string identity = $"{p.OpenMatch}/{p.Title}/{p.Button}/{p.Pattern}/{p.Rate}/{p.Raw}/{p.Left?.Raw}/{p.Right?.Raw}";
            if (p.MatchMode == "team") identity = "team/" + identity;
            if (visible && Read<string>(visibleKey) == identity) return null;
            string? round = p.MatchId != null && p.Round != null ? $"{p.MatchId}/{p.Round}/{p.Attempt}" : null;
            var existing = Get(p.Id);
            if (round != null && Scalar("SELECT id FROM plays WHERE profile=$0 AND roundId=$1", p.Profile,round) is string oldId)
            {
                if (Get(oldId) is not { Status: States.Review } old || old.Play.Reviewed || !p.Ended ||
                    old.Play.Title != null && old.Play.Title != p.Title && !replaceReview) return null;
                if (oldId != p.Id)
                {
                    if (!review || p.Left?.Raw == null || p.Right?.Raw == null ||
                        old.Play.Left?.Raw == p.Left.Raw && old.Play.Right?.Raw == p.Right.Raw) return null;
                    p = Recognition.Tracker.MergeRound(old.Play, p);
                }
                existing = old;
                replaceReview = true;
            }
            // An unnumbered attempt may already have a provisional review and panel.
            // Promote that same ID only after resolving its row in this match.
            if (round != null && existing is { Status:States.Review, Play.Round:null, Play.Reviewed:false } &&
                existing.Play.MatchId == p.MatchId && existing.Play.Attempt == p.Attempt && existing.Play.Title == p.Title &&
                existing.Play.Button == p.Button && existing.Play.Pattern == p.Pattern && p.Ended && p.ResultsMatched)
                replaceReview = true;
            if (replaceReview)
            {
                if (auto && Settings.Profile != p.Profile) return null;
                if (existing?.Status != States.Review || existing.Play.Profile != p.Profile) return null;
                if (p.Reviewed)
                {
                    // A user can choose a song and chart, never edit a numeric result.
                    var original = existing.Play;
                    if (p.Rate != original.Rate || p.Mc != original.Mc || p.Raw != original.Raw ||
                        p.Breaks != original.Breaks || p.Judge != original.Judge || p.Side != original.Side ||
                        !original.Ended || original.Battle && (!original.IdentitySeen || !original.OpenMatch && !original.ResultsMatched) ||
                        p.Attempt != original.Attempt || p.MatchId != original.MatchId ||
                        p.Round != original.Round) throw new InvalidDataException("자동으로 읽은 성적은 수정할 수 없습니다.");
                    p = original with { Title = p.Title, Button = p.Button, Pattern = p.Pattern,
                        Name = catalog.Get(p.Title)?.Name ?? "", Reviewed = true, Jacket = null, Trusted = false, Reason = "수동 확인" };
                    auto = false;
                    Exec("INSERT OR IGNORE INTO corrections VALUES($0,$1,$2)", p.Id,Format.Encode(original),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                }
                else if (existing.Play.Source != "live" || p.Source != "live") return null;
                p = p with { At = existing.Play.At, Session = existing.Play.Session };
            }
            else if (existing != null) return null;
            if (!review && !p.Complete(catalog)) throw new InvalidDataException("채보, 판정, 정확도, 콤보를 확인해 주세요.");
            var remote = Remote(p); var local = Local(p);
            var prior = remote == null ? local : local == null ? remote : new Best(Math.Max(remote.Rate, local.Rate), remote.Mc || local.Mc);
            p = p with { Prior = prior?.Rate, PriorMc = prior?.Mc, RemoteBasis = remote != null && remote.Rate == prior?.Rate };
            bool eligible = auto && !review && p.CanAuto(Settings);
            string state = review ? States.Review : eligible ? States.Pending : States.Local;
            string note = review ? p.Reason : p.Reviewed ? "수동 확인 · 이 PC에만 저장됨" : !eligible ? "자동 등록 대상이 아닙니다." : "";
            if (!review) p = p with { Left = null, Right = null, Preview = null };
            using var insert = Cmd("""
               INSERT OR IGNORE INTO plays(id,profile,ts,session,title,button,pattern,judge,rate,mc,data,state,note,sourceId,roundId)
               VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14)
               ON CONFLICT(id) DO UPDATE SET title=excluded.title,button=excluded.button,pattern=excluded.pattern,
               judge=excluded.judge,rate=excluded.rate,mc=excluded.mc,data=excluded.data,state=excluded.state,note=excluded.note,
               roundId=COALESCE(plays.roundId,excluded.roundId)
               WHERE plays.profile=excluded.profile AND plays.state=$15 AND $16=1
               """, p.Id,p.Profile,p.At,p.Session,p.Title,p.Button,p.Pattern,p.Judge,p.Rate,p.Mc,Format.Encode(p),state,note,p.SourceId,round,States.Review,replaceReview);
            if (insert.ExecuteNonQuery() == 0) return null;
            if (visible) Write(visibleKey,identity);
            if (eligible) Exec("INSERT INTO queue(id) VALUES($0)", p.Id);
            tx.Commit();
            return new LedgerRow(p,state,note);
        }
    }

    public LedgerRow? Correct(string id, int profile, Catalog catalog, Song song, int button, string pattern)
    {
        lock (gate)
        {
            if (Get(id) is not { Status: States.Review } row || row.Play.Profile != profile) return null;
            var p = row.Play with { Title = song.Title, Name = song.Name, Button = button, Pattern = pattern,
                Reviewed = true, Trusted = false, Jacket = null, Reason = "수동 확인" };
            return Save(p, catalog, false, false, true);
        }
    }
    public void Exclude(string id, int profile)
    {
        lock (gate) Exec("UPDATE plays SET state=$0,note='사용자 제외' WHERE profile=$1 AND id=$2 AND state=$3",States.Excluded,profile,id,States.Review);
    }
    public void Delete(string id, int profile)
    {
        lock (gate) Exec("DELETE FROM plays WHERE id=$0 AND profile=$1 AND state!=$2",id,profile,States.Checking);
    }

    public (LedgerRow Row, bool Uncertain)? Take(int profile)
    {
        lock (gate)
        {
            if (profile <= 0 || NeedsKey(profile) || Settings.Profile != profile) return null;
            using var tx = db.BeginTransaction();
            using var cmd = Cmd("""
                SELECT p.id,uncertain FROM queue q JOIN plays p ON q.id=p.id
                WHERE profile=$0 AND due<=$1 AND state IN ($2,$3)
                ORDER BY due,ts,p.rowid LIMIT 1
                """, profile,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),States.Pending,States.Checking);
            string id; bool uncertain;
            using (var r = cmd.ExecuteReader())
            {
                if (!r.Read()) return null;
                id = r.GetString(0); uncertain = r.GetBoolean(1);
            }
            var row = Get(id)!;
            Exec("UPDATE plays SET state=$1 WHERE id=$0",id,States.Checking);
            // Only one worker can lease this item. Reset the lease when the process restarts.
            Exec("UPDATE queue SET due=9223372036854775807 WHERE id=$0",id);
            tx.Commit();
            return (row,uncertain);
        }
    }
    public void HaltUploads(int profile, string reason, string? rejected = null)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            Write($"auth/{profile}","expired");
            if (rejected != null) Exec("UPDATE queue SET uncertain=0 WHERE id=$0",rejected);
            Exec("UPDATE plays SET state=$1,note=$2 WHERE profile=$0 AND id IN (SELECT id FROM queue)", profile,States.Error,reason);
            Exec("UPDATE queue SET due=0 WHERE id IN (SELECT id FROM plays WHERE profile=$0)",profile);
            tx.Commit();
        }
    }
    public void MarkPost(string id)
    {
        lock (gate) Exec("UPDATE queue SET uncertain=1 WHERE id=$0", id);
    }
    public void Finish(string id, string state, string note, int? retrySeconds = null, bool rejected = false, Play? accepted = null)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            if (accepted?.Id == id && state == States.Posted)
                Exec("INSERT OR REPLACE INTO records VALUES($0,$1,$2,$3,$4,$5,$6)",accepted.Profile,accepted.Title,
                    accepted.Button,accepted.Pattern,accepted.Judge,accepted.Rate,accepted.Mc);
            Exec("UPDATE plays SET state=$1,note=$2 WHERE id=$0",id,state,note);
            if (retrySeconds == null) Exec("DELETE FROM queue WHERE id=$0",id);
            else Exec("UPDATE queue SET attempts=attempts+1,due=$1,uncertain=CASE WHEN $2 THEN 0 ELSE uncertain END WHERE id=$0",
                id, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + retrySeconds, rejected);
            tx.Commit();
        }
    }
    public void Dispose() { lock (gate) db.Dispose(); }
}
