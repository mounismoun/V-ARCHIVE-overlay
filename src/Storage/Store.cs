using Microsoft.Data.Sqlite;
namespace VTrack.Storage;

internal static class States
{
    public const string Review = "검토 필요", Local = "로컬 저장", Pending = "전송 대기", Checking = "확인 중",
        Posted = "갱신 확인", Unchanged = "기록 유지", Manual = "전송 확인", Error = "전송 중단", Recheck = "재조회";
}
internal record RemoteRecord(int Title, string Pattern, decimal Score, bool MaxCombo, DateTimeOffset? UpdatedAt, string? Judge = null);
internal record RemoteSet(bool Success, int UserNo, string Nickname, int Button, int Count, RemoteRecord[] Records);
internal record SyncInfo(long LastFull, long LastSync);

internal sealed class Store : IDisposable
{
    readonly SqliteConnection db;
    readonly object gate = new();
    public JacketCache Jackets { get; }
    public Store(string folder)
    {
        Jackets = new JacketCache(Path.Combine(folder, "Jackets"));
        Directory.CreateDirectory(folder);
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "vtrack.db"), Pooling = false }.ToString());
        db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;
            PRAGMA busy_timeout=3000;
            CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY,v TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS remote(
               profile INTEGER, title INTEGER, button INTEGER, pattern TEXT, rate INTEGER, mc INTEGER,
               PRIMARY KEY(profile,title,button,pattern));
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
            UPDATE plays SET state='재조회', note='이전 전송 상태 확인' WHERE state='확인 중';
            """);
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
        set { lock (gate) Write("prefs", value); }
    }
    public void UpdateSongs(string json) { lock (gate) Exec("INSERT OR REPLACE INTO meta VALUES('songs',$0)", json); }
    public Catalog Songs()
    {
        lock (gate)
        {
            try { if (Read<Song[]>("songs") is { } songs) return new Catalog(songs, Jackets); }
            catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException) { }
            return new Catalog(Catalog.Load().Songs, Jackets);
        }
    }
    public SyncInfo? Synced(int profile, int button) { lock (gate) return Read<SyncInfo>($"sync/{profile}/{button}"); }
    public int RemoteCount(int profile) { lock (gate) return Convert.ToInt32(Scalar("SELECT count(*) FROM remote WHERE profile=$0", profile)); }
    public void Merge(RemoteSet batch, int? title = null, bool incremental = false, long? started = null)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            if (title.HasValue) Exec("DELETE FROM remote WHERE profile=$0 AND button=$1 AND title=$2", batch.UserNo, batch.Button, title);
            else if (!incremental) Exec("DELETE FROM remote WHERE profile=$0 AND button=$1", batch.UserNo, batch.Button);
            foreach (var r in batch.Records)
            {
                Exec("INSERT OR REPLACE INTO remote VALUES($0,$1,$2,$3,$4,$5)", batch.UserNo, r.Title, batch.Button, r.Pattern, (int)decimal.Round(r.Score * 100), r.MaxCombo);
            }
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
        if (p.Judge != "NM" || p.Profile == 0) return null;
        lock (gate)
        {
            using var cmd = Cmd("SELECT rate,mc FROM remote WHERE profile=$0 AND title=$1 AND button=$2 AND pattern=$3", p.Profile, p.Title, p.Button, p.Pattern);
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
              AND judge=$4 AND state!=$5 AND id!=$6
              """, p.Profile, p.Title, p.Button, p.Pattern, p.Judge, States.Review, p.Id);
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
    public List<LedgerRow> Recent(int profile, bool review = false, string? session = null, int limit = 500)
    {
        lock (gate)
        {
            using var cmd = Cmd(RowSql + "WHERE profile=$0 AND (state=$1)=$2 AND ($3 IS NULL OR session=$3) ORDER BY ts DESC,p.rowid DESC LIMIT $4", profile, States.Review, review, session, limit);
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
            using var cmd = Cmd("SELECT count(*),coalesce(sum(state=$1),0),count(q.id) FROM plays p LEFT JOIN queue q ON p.id=q.id WHERE profile=$0", user, States.Review);
            using var r = cmd.ExecuteReader(); r.Read();
            int review = r.GetInt32(1); return (r.GetInt32(0) - review, review, r.GetInt32(2));
        }
    }
    // A play and its job are committed together. The signed-in profile is also part of each uniqueness constraint.
    public LedgerRow? Save(Play p, Catalog catalog, bool review, bool auto, bool replaceReview = false)
    {
        if (p.Conflict) { review = true; p = p with { Trusted = false, Reason = p.SongCheck }; }
        if (review && !p.HasReading) return null;
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            // A final scoreboard may follow a ROUND draft that already reached review.
            // Amend only that unconfirmed row, never a confirmed record or a different song.
            if (review && p.MatchId != null && p.Round != null && p.Ended &&
                Scalar("SELECT id FROM plays WHERE profile=$0 AND roundId=$1", p.Profile, $"{p.MatchId}/{p.Round}") is string oldId &&
                Get(oldId) is { Status: States.Review } old && (old.Play.Title == p.Title || old.Play.Title == null))
            {
                if (p.Left?.Raw != null && p.Right?.Raw != null)
                {
                    if (old.Play.Left?.Raw == p.Left.Raw && old.Play.Right?.Raw == p.Right.Raw) return null;
                    p = Recognition.Tracker.MergeRound(old.Play, p) with { Id = oldId, At = old.Play.At, Preview = old.Play.Preview ?? p.Preview };
                }
                else if (!old.Play.Ended)
                    p = old.Play with { Ended = true, Reason = p.Reason };
                else return null;
                replaceReview = true;
            }
            if (replaceReview)
            {
                if (Get(p.Id)?.Status != States.Review) throw new InvalidOperationException("이미 처리된 기록입니다.");
                Exec("DELETE FROM plays WHERE id=$0 AND profile=$1 AND state=$2", p.Id, p.Profile, States.Review);
            }
            if (!review && !p.Complete(catalog)) throw new InvalidDataException("채보, 판정, 정확도, 콤보를 확인해 주세요.");
            var remote = Remote(p); var local = Local(p);
            var prior = remote == null ? local : local == null ? remote : new Best(Math.Max(remote.Rate, local.Rate), remote.Mc || local.Mc);
            p = p with { Prior = prior?.Rate, PriorMc = prior?.Mc, RemoteBasis = remote != null && remote.Rate == prior?.Rate };
            bool eligible = auto && !review && p.Profile > 0 && p.CanAuto(Settings) &&
                (remote == null || p.Rate > remote.Rate || p.Mc == true && !remote.Mc);
            string state = review ? States.Review : eligible ? States.Pending : States.Local;
            string note = review ? p.Reason : p.Judge != "NM" ? "특수 판정은 직접 확인 후 전송" :
                !eligible && auto && remote != null && p.Rate <= remote.Rate && (p.Mc != true || remote.Mc) ? "기존 기록 유지" : "";
            if (!review) p = p with { Left = null, Right = null, Preview = null };
            string? round = p.MatchId != null && p.Round != null ? $"{p.MatchId}/{p.Round}" : null;
            using var insert = Cmd("""
               INSERT OR IGNORE INTO plays(id,profile,ts,session,title,button,pattern,judge,rate,mc,data,state,note,sourceId,roundId)
               VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14)
               """, p.Id, p.Profile, p.At, p.Session, p.Title, p.Button, p.Pattern, p.Judge, p.Rate, p.Mc, Format.Encode(p), state, note, p.SourceId, round);
            if (insert.ExecuteNonQuery() == 0) return null;
            if (eligible) Exec("INSERT INTO queue(id) VALUES($0)", p.Id);
            tx.Commit();
            return new LedgerRow(p, state, note);
        }
    }

    public void Delete(string id, int profile)
    {
        lock (gate) Exec("DELETE FROM plays WHERE id=$0 AND profile=$1 AND state!=$2", id, profile, States.Checking);
    }
    public void Enqueue(string id, int profile)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            var row = Get(id);
            if (profile <= 0 || row == null || row.Play.Profile != profile || row.Status is States.Review or States.Checking or States.Posted)
                throw new InvalidOperationException("전송할 수 없는 기록입니다.");
            Exec("INSERT OR REPLACE INTO queue(id,approved) VALUES($0,1)", id);
            Exec("UPDATE plays SET state=$1,note='' WHERE id=$0", id, States.Pending);
            tx.Commit();
        }
    }
    public (LedgerRow Row, bool Approved, bool Uncertain)? Take(int profile, bool allowAuto)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            using var cmd = Cmd("""
                SELECT p.id,approved,uncertain FROM queue q JOIN plays p ON q.id=p.id
                WHERE profile=$0 AND due<=$1 AND (approved=1 OR $2) AND state!=$3
                ORDER BY approved DESC,ts LIMIT 1
                """, profile, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), allowAuto, States.Checking);
            string id; bool approved, uncertain;
            using (var r = cmd.ExecuteReader())
            {
                if (!r.Read()) return null;
                id = r.GetString(0); approved = r.GetBoolean(1); uncertain = r.GetBoolean(2);
            }
            var row = Get(id)!;
            Exec("UPDATE plays SET state=$1 WHERE id=$0", id, States.Checking);
            tx.Commit();
            return (row, approved, uncertain);
        }
    }
    public void HaltUploads(int profile, string reason)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            Exec("UPDATE plays SET state=$1,note=$2 WHERE profile=$0 AND id IN (SELECT id FROM queue)", profile, States.Error, reason);
            Exec("DELETE FROM queue WHERE id IN (SELECT id FROM plays WHERE profile=$0)", profile);
            var current = Settings;
            if (current.Profile == profile) Settings = current with { AutoUpload = false };
            tx.Commit();
        }
    }
    public void MarkPost(string id)
    {
        lock (gate) Exec("UPDATE queue SET uncertain=1 WHERE id=$0", id);
    }
    public void Finish(string id, string state, string note, int? retrySeconds = null)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            Exec("UPDATE plays SET state=$1,note=$2 WHERE id=$0", id, state, note);
            if (retrySeconds == null) Exec("DELETE FROM queue WHERE id=$0", id);
            else Exec("UPDATE queue SET attempts=attempts+1,due=$1 WHERE id=$0", id, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + retrySeconds);
            tx.Commit();
        }
    }
    public void Dispose() { lock (gate) db.Dispose(); }
}
