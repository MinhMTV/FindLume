using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Concurrent;

namespace Findlume.Core;

public record Scan(int Checked, int Updated, int Removed, int Failed, int Skipped = 0, bool Complete = true);
public record IndexJob(Guid Id, string Collection, string State, int Progress, Scan? Result, string? ErrorCode, DateTimeOffset CreatedUtc, int Total = 0);
public record PendingFileChange(string Collection, string RelativePath, int Attempts, DateTimeOffset NotBeforeUtc);
public sealed partial class Engine
{
    readonly string connection;
    readonly IEmbeddingProvider? model;
    readonly IContentExtractor extractor;
    readonly SemaphoreSlim writer = new(1,1);
    readonly ConcurrentDictionary<string,string> roots = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string,IndexPolicy> policies = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string,string> Roots => roots;
    public IReadOnlyDictionary<string,IndexPolicy> Policies => policies;
    public string? Model => model?.Revision;

    public Engine(string database, IEnumerable<Collection> collections, IEmbeddingProvider? provider = null,
        IContentExtractor? content = null)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = database, ForeignKeys = true, DefaultTimeout = 10 }.ToString();
        model = provider;
        extractor = content ?? new Extractor();
        var configured = collections.ToArray();
        foreach (var collection in configured)
        {
            if (!roots.TryAdd(collection.Id, Path.GetFullPath(collection.Root))) throw new ArgumentException($"Duplicate source ID '{collection.Id}'.", nameof(collections));
            policies[collection.Id] = (collection.Policy ?? IndexPolicy.Default).Validate();
        }
        using var db = Open();
        using (var setup = Sql(db, "PRAGMA busy_timeout=10000; PRAGMA journal_mode=WAL;")) setup.ExecuteNonQuery();
        Migrate(db);
        using var tx = db.BeginTransaction();
        var old = new Dictionary<string,string>();
        using (var q=Sql(db,"SELECT id,location FROM roots",tx))
        using (var r=q.ExecuteReader()) while(r.Read()) old.Add(r.GetString(0),r.GetString(1));
        foreach (var (id,path) in old)
            if (!Roots.TryGetValue(id,out var active) || active != path)
            {
                using var delete = Sql(db,"DELETE FROM docs WHERE source=$id; DELETE FROM entries WHERE source=$id; DELETE FROM roots WHERE id=$id",tx,("$id",id));
                delete.ExecuteNonQuery();
            }
        foreach(var (id,path) in Roots)
        {
            using var add = Sql(db,"INSERT OR IGNORE INTO roots VALUES($id,$path)",tx,("$id",id),("$path",path));
            add.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public async Task ReconfigureCollectionsAsync(IEnumerable<Collection> collections, CancellationToken token = default)
    {
        var configured = collections.ToArray();
        var next = new Dictionary<string, Collection>(StringComparer.Ordinal);
        foreach (var collection in configured)
        {
            var normalized = collection with { Root = Path.GetFullPath(collection.Root), Policy = (collection.Policy ?? IndexPolicy.Default).Validate() };
            if (!next.TryAdd(normalized.Id, normalized)) throw new ArgumentException($"Duplicate source ID '{normalized.Id}'.", nameof(collections));
        }

        await writer.WaitAsync(token);
        try
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var existing = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var query = Sql(db, "SELECT id,location FROM roots", tx))
            using (var reader = query.ExecuteReader())
                while (reader.Read()) existing[reader.GetString(0)] = reader.GetString(1);

            foreach (var (id, path) in existing)
            {
                if (!next.TryGetValue(id, out var replacement) || !string.Equals(path, replacement.Root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    using var remove = Sql(db, "DELETE FROM docs WHERE source=$id; DELETE FROM entries WHERE source=$id; DELETE FROM file_changes WHERE source=$id; DELETE FROM index_jobs WHERE collection=$id; DELETE FROM roots WHERE id=$id", tx, ("$id", id));
                    remove.ExecuteNonQuery();
                }
            }
            foreach (var collection in next.Values)
            {
                using var save = Sql(db, "INSERT INTO roots(id,location) VALUES($id,$path) ON CONFLICT(id) DO UPDATE SET location=excluded.location", tx,
                    ("$id", collection.Id), ("$path", collection.Root));
                save.ExecuteNonQuery();
            }
            tx.Commit();

            roots.Clear();
            policies.Clear();
            foreach (var collection in next.Values)
            {
                roots[collection.Id] = collection.Root;
                policies[collection.Id] = collection.Policy!;
            }
        }
        finally { writer.Release(); }
    }

    SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }

    static void Migrate(SqliteConnection db)
    {
        const int current = 8;
        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version > current) throw new InvalidDataException($"Database schema {version} is newer than supported schema {current}.");
            if (version < 1)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, """
                    CREATE TABLE docs(
                      id TEXT PRIMARY KEY, source TEXT NOT NULL, path TEXT NOT NULL,
                      ext TEXT, signature TEXT, revision TEXT, UNIQUE(source,path));
                    CREATE TABLE chunks(
                      id INTEGER PRIMARY KEY, doc TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE,
                      body TEXT NOT NULL, locator TEXT NOT NULL, vector BLOB);
                    CREATE INDEX doc_idx ON chunks(doc);
                    CREATE VIRTUAL TABLE ft USING fts5(body,path);
                    CREATE TRIGGER remove_ft AFTER DELETE ON chunks BEGIN
                      DELETE FROM ft WHERE rowid=old.id;
                    END;
                    CREATE TABLE roots(id TEXT PRIMARY KEY, location TEXT);
                    PRAGMA user_version=1;
                    """, transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version < 2)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, """
                    CREATE TABLE index_jobs(
                      id TEXT PRIMARY KEY,
                      collection TEXT NOT NULL,
                      state TEXT NOT NULL CHECK(state IN ('queued','running','partial','ready','failed','cancelled')),
                      progress INTEGER NOT NULL DEFAULT 0,
                      checked INTEGER NOT NULL DEFAULT 0,
                      updated INTEGER NOT NULL DEFAULT 0,
                      removed INTEGER NOT NULL DEFAULT 0,
                      failed INTEGER NOT NULL DEFAULT 0,
                      error_code TEXT,
                      created_utc TEXT NOT NULL,
                      updated_utc TEXT NOT NULL);
                    CREATE INDEX index_jobs_collection_time ON index_jobs(collection, created_utc DESC);
                    PRAGMA user_version=2;
                    """, transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version < 3)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, """
                    ALTER TABLE chunks ADD COLUMN vector_model TEXT;
                    ALTER TABLE chunks ADD COLUMN vector_dim INTEGER;
                    UPDATE chunks SET
                      vector_model=(SELECT revision FROM docs WHERE docs.id=chunks.doc),
                      vector_dim=length(vector)/4
                    WHERE vector IS NOT NULL;
                    PRAGMA user_version=3;
                    """, transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version < 4)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, "ALTER TABLE index_jobs ADD COLUMN has_result INTEGER NOT NULL DEFAULT 0; PRAGMA user_version=4;", transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version < 5)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, """
                    CREATE TABLE entries(
                      id TEXT PRIMARY KEY, source TEXT NOT NULL, path TEXT NOT NULL,
                      name TEXT NOT NULL, ext TEXT NOT NULL, is_directory INTEGER NOT NULL,
                      size INTEGER, modified_utc TEXT NOT NULL, generation TEXT NOT NULL,
                      UNIQUE(source,path));
                    CREATE INDEX entries_name_idx ON entries(source,name);
                    CREATE INDEX entries_ext_idx ON entries(source,ext);
                    PRAGMA user_version=5;
                    """, transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version < 6)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, "ALTER TABLE index_jobs ADD COLUMN skipped INTEGER NOT NULL DEFAULT 0; ALTER TABLE index_jobs ADD COLUMN complete INTEGER NOT NULL DEFAULT 1; PRAGMA user_version=6;", transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version < 7)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, """
                    CREATE TABLE file_changes(
                      source TEXT NOT NULL,
                      path TEXT NOT NULL,
                      attempts INTEGER NOT NULL DEFAULT 0,
                      not_before_utc TEXT NOT NULL,
                      updated_utc TEXT NOT NULL,
                      last_error TEXT,
                      PRIMARY KEY(source,path));
                    CREATE INDEX file_changes_due_idx ON file_changes(not_before_utc);
                    PRAGMA user_version=7;
                    """, transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        using (var versionQuery = Sql(db, "PRAGMA user_version"))
        {
            var version = Convert.ToInt32(versionQuery.ExecuteScalar());
            if (version < 8)
            {
                using var transaction = db.BeginTransaction();
                using var migration = Sql(db, "ALTER TABLE index_jobs ADD COLUMN total INTEGER NOT NULL DEFAULT 0; PRAGMA user_version=8;", transaction);
                migration.ExecuteNonQuery();
                transaction.Commit();
            }
        }
    }
    static SqliteCommand Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null,
        params (string key,object? value)[] args)
    {
        var q = db.CreateCommand();
        q.CommandText=sql;
        q.Transaction=tx;
        foreach(var (key,value) in args) q.Parameters.AddWithValue(key,value ?? DBNull.Value);
        return q;
    }
    public object Stats()
    {
        using var db = Open();
        using var q = Sql(db, """
            SELECT source, COUNT(DISTINCT docs.id), COUNT(chunks.id),
                SUM(CASE WHEN vector IS NOT NULL AND revision=$rev THEN 1 ELSE 0 END)
            FROM docs JOIN chunks ON docs.id=chunks.doc GROUP BY source
            """, null, ("$rev",Model));
        using var r = q.ExecuteReader();
        var counts = new List<object>();
        while (r.Read()) counts.Add(new {collection=r.GetString(0), documents=r.GetInt64(1), passages=r.GetInt64(2), embedded=r.GetInt64(3)});
        return new {model=Model, collections=Roots.Keys, counts};
    }

    public IndexJob[] GetJobs()
    {
        using var db = Open();
        using var q = Sql(db, """
            SELECT id,collection,state,progress,checked,updated,removed,failed,error_code,created_utc,has_result,skipped,complete,total
            FROM index_jobs ORDER BY created_utc DESC
            """);
        using var r = q.ExecuteReader();
        var jobs = new List<IndexJob>();
        while (r.Read())
        {
            Scan? result = r.GetInt32(10)==0 ? null : new Scan(r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(11), r.GetInt32(12) != 0);
            var state = r.GetString(2);
            if (state == "running") state = "queued";
            jobs.Add(new(Guid.Parse(r.GetString(0)), r.GetString(1), state, r.GetInt32(3), result,
                r.IsDBNull(8) ? null : r.GetString(8), DateTimeOffset.Parse(r.GetString(9)), r.GetInt32(13)));
        }
        return jobs.ToArray();
    }

    public void SaveJob(IndexJob job)
    {
        using var db = Open();
        using var q = Sql(db, """
            INSERT INTO index_jobs(id,collection,state,progress,checked,updated,removed,failed,error_code,created_utc,updated_utc,has_result,skipped,complete,total)
            VALUES($id,$collection,$state,$progress,$checked,$updated,$removed,$failed,$error,$created,$now,$has_result,$skipped,$complete,$total)
            ON CONFLICT(id) DO UPDATE SET
              state=excluded.state, progress=excluded.progress, checked=excluded.checked,
              updated=excluded.updated, removed=excluded.removed, failed=excluded.failed,
              error_code=excluded.error_code, updated_utc=excluded.updated_utc, has_result=excluded.has_result,
              skipped=excluded.skipped, complete=excluded.complete, total=excluded.total;
            """, null,
            ("$id", job.Id.ToString("D")), ("$collection", job.Collection), ("$state", job.State),
            ("$progress", job.Progress), ("$checked", job.Result?.Checked??0), ("$updated", job.Result?.Updated??0),
            ("$removed", job.Result?.Removed??0), ("$failed", job.Result?.Failed??0), ("$error", job.ErrorCode),
            ("$has_result", job.Result is null?0:1), ("$skipped", job.Result?.Skipped ?? 0), ("$complete", job.Result?.Complete == false ? 0 : 1), ("$total", job.Total),
            ("$created", job.CreatedUtc.ToString("O")), ("$now", DateTimeOffset.UtcNow.ToString("O")));
        q.ExecuteNonQuery();
    }

    public void QueueFileChange(string source, string relativePath)
    {
        if (!Roots.ContainsKey(source) || !IsSafeRelativePath(relativePath)) throw new ArgumentException("Invalid source path.");
        var now = DateTimeOffset.UtcNow;
        using var db = Open();
        using var q = Sql(db, """
            INSERT INTO file_changes(source,path,attempts,not_before_utc,updated_utc,last_error)
            VALUES($source,$path,0,$due,$now,NULL)
            ON CONFLICT(source,path) DO UPDATE SET attempts=0,not_before_utc=excluded.not_before_utc,
              updated_utc=excluded.updated_utc,last_error=NULL;
            """, null, ("$source", source), ("$path", relativePath),
            ("$due", now.AddMilliseconds(500).ToString("O")), ("$now", now.ToString("O")));
        q.ExecuteNonQuery();
    }

    public PendingFileChange[] GetPendingFileChanges(int limit = 64)
    {
        using var db = Open();
        using var q = Sql(db, "SELECT source,path,attempts,not_before_utc FROM file_changes WHERE not_before_utc <= $now ORDER BY not_before_utc,updated_utc LIMIT $limit",
            null, ("$now", DateTimeOffset.UtcNow.ToString("O")), ("$limit", Math.Clamp(limit, 1, 256)));
        using var r = q.ExecuteReader();
        var pending = new List<PendingFileChange>();
        while (r.Read()) pending.Add(new(r.GetString(0), r.GetString(1), r.GetInt32(2), DateTimeOffset.Parse(r.GetString(3))));
        return pending.ToArray();
    }

    public bool IsKnownDirectory(string source, string relativePath)
    {
        if (!Roots.ContainsKey(source) || !IsSafeRelativePath(relativePath)) return false;
        using var db = Open();
        var prefix = relativePath + Path.DirectorySeparatorChar;
        using var q = Sql(db, "SELECT 1 FROM entries WHERE source=$source AND ((path=$path AND is_directory=1) OR substr(path,1,length($prefix))=$prefix) LIMIT 1", null,
            ("$source", source), ("$path", relativePath), ("$prefix", prefix));
        return q.ExecuteScalar() is not null;
    }

    public void CompleteFileChange(string source, string relativePath)
    {
        using var db = Open();
        using var q = Sql(db, "DELETE FROM file_changes WHERE source=$source AND path=$path", null,
            ("$source", source), ("$path", relativePath));
        q.ExecuteNonQuery();
    }

    public void RetryFileChange(PendingFileChange change, string errorCode)
    {
        var attempts = change.Attempts + 1;
        var delay = TimeSpan.FromSeconds(Math.Min(300, 2 * Math.Pow(2, Math.Min(attempts, 7))));
        var now = DateTimeOffset.UtcNow;
        using var db = Open();
        using var q = Sql(db, "UPDATE file_changes SET attempts=$attempts,not_before_utc=$due,updated_utc=$now,last_error=$error WHERE source=$source AND path=$path",
            null, ("$attempts", attempts), ("$due", now.Add(delay).ToString("O")), ("$now", now.ToString("O")),
            ("$error", errorCode), ("$source", change.Collection), ("$path", change.RelativePath));
        q.ExecuteNonQuery();
    }

    static bool IsSafeRelativePath(string path) => !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path) &&
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.None)
            .All(part => part.Length > 0 && part is not "." and not ".." && Sources.Allowed(part));

    public async Task<Scan> Reconcile(string source, CancellationToken token=default, Action<int,int>? progress=null)
    {
        var root = Roots[source];
        var policy = Policies[source];
        await writer.WaitAsync(token);
        try
        {
            using var db = Open();
            var (catalog, catalogComplete) = Sources.Catalog(root, token, policy);
            var generation = Guid.NewGuid().ToString("N");
            using (var tx = db.BeginTransaction())
            {
                foreach (var item in catalog)
                {
                    token.ThrowIfCancellationRequested();
                    var entryId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source + "\0" + item.RelativePath)));
                    using var save = Sql(db, """
                        INSERT INTO entries(id,source,path,name,ext,is_directory,size,modified_utc,generation)
                        VALUES($id,$source,$path,$name,$ext,$directory,$size,$modified,$generation)
                        ON CONFLICT(source,path) DO UPDATE SET name=excluded.name,ext=excluded.ext,
                          is_directory=excluded.is_directory,size=excluded.size,modified_utc=excluded.modified_utc,generation=excluded.generation;
                        """, tx, ("$id", entryId), ("$source", source), ("$path", item.RelativePath),
                        ("$name", Path.GetFileName(item.RelativePath)), ("$ext", Path.GetExtension(item.RelativePath).ToLowerInvariant()),
                        ("$directory", item.IsDirectory ? 1 : 0), ("$size", item.Length),
                        ("$modified", item.LastWriteUtc.ToString("O")), ("$generation", generation));
                    save.ExecuteNonQuery();
                }
                if (catalogComplete)
                {
                    using var stale = Sql(db, "DELETE FROM entries WHERE source=$source AND generation<>$generation", tx,
                        ("$source", source), ("$generation", generation));
                    stale.ExecuteNonQuery();
                }
                tx.Commit();
            }
            var known = new Dictionary<string,string>();
            using(var q=Sql(db,"SELECT path,signature FROM docs WHERE source=$s", null,("$s",source)))
            using(var r=q.ExecuteReader()) while(r.Read()) known.Add(r.GetString(0),r.GetString(1));
            var sourceFiles = Sources.Files(root, policy, token);
            var total = sourceFiles.Paths.Count;
            int seen=0, updated=0, removed=0, failed=0, skipped=0;
            foreach (var file in sourceFiles.Paths)
            {
                token.ThrowIfCancellationRequested();
                seen++; progress?.Invoke(seen, total);
                var hasPrior = known.TryGetValue(file, out var last);
                try
                {
                    if (!Sources.Safe(root,file,policy.ContentExtensions)) continue;
                    await using var stream = File.OpenRead(Path.Combine(root,file));
                    if (stream.Length>policy.MaxFileBytes)
                    {
                        if (hasPrior)
                        {
                            using var removeTx = db.BeginTransaction();
                            using var delete = Sql(db,"DELETE FROM docs WHERE source=$s AND path=$p",removeTx,("$s",source),("$p",file));
                            delete.ExecuteNonQuery(); removeTx.Commit(); known.Remove(file); removed++;
                        }
                        skipped++;
                        continue;
                    }
                    var bytes = new byte[stream.Length];
                    await stream.ReadExactlyAsync(bytes,token);
                    var signature = Convert.ToHexString(SHA256.HashData(bytes)) + ":v2:" + Model;
                    if (signature == last) { known.Remove(file); continue; }
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    var parts = extractor.Read(ext,bytes,token)
                        .SelectMany(part=>(model?.Split(part.Text,480)??[part.Text]).Select(text=>part with {Text=text}))
                        .Take(2001).ToList();
                    if (parts.Count > 2000 || parts.Count==0) throw new InvalidDataException();
                    var rows = parts.Select(p=>{
                        token.ThrowIfCancellationRequested();
                        var vec = model?.Embed(p.Text,false);
                        return (p, blob: vec==null ? null : MemoryMarshal.AsBytes(vec.AsSpan()).ToArray());
                    }).ToList();
                    var id=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source+"\0"+file)));
                    using var tx=db.BeginTransaction();
                    using var doc=Sql(db,"""
                        DELETE FROM docs WHERE id=$id;
                        INSERT INTO docs VALUES($id,$s,$p,$ext,$sig,$rev);
                        """,tx,("$id",id),("$s",source),("$p",file),("$ext",ext),("$sig",signature),("$rev",Model));
                    doc.ExecuteNonQuery();
                    foreach(var (part,blob) in rows)
                    {
                        using var insert=Sql(db,"""
                            INSERT INTO chunks(doc,body,locator,vector,vector_model,vector_dim) VALUES($id,$txt,$loc,$vec,$model,$dim);
                            INSERT INTO ft(rowid,body,path) VALUES(last_insert_rowid(),$txt,$path);
                            """,tx,("$id",id),("$txt",part.Text),("$loc",part.Location),("$vec",blob),
                            ("$model",blob==null?null:Model),("$dim",blob==null?null:blob.Length/sizeof(float)),("$path",file));
                        insert.ExecuteNonQuery();
                    }
                    tx.Commit();
                    known.Remove(file);
                    updated++;
                }
                catch(Exception ex) when (ex is not OperationCanceledException and not SqliteException and not OutOfMemoryException)
                {
                    known.Remove(file);
                    failed++; // leave previous consistent revision intact, flag scan as incomplete
                }
            }
            token.ThrowIfCancellationRequested();
            if (sourceFiles.Complete)
            {
                using var cleanup = db.BeginTransaction();
                foreach (var path in known.Keys)
                {
                    using var remove=Sql(db,"DELETE FROM docs WHERE source=$s AND path=$p",cleanup,("$s",source),("$p",path));
                    remove.ExecuteNonQuery();
                }
                removed += known.Count;
                cleanup.Commit();
            }
            return new Scan(seen,updated,removed,failed,skipped,catalogComplete && sourceFiles.Complete);
        }
        finally { writer.Release(); }
    }

    public async Task<Scan> ReconcileFile(string source, string relativePath, CancellationToken token = default)
    {
        if (!Roots.TryGetValue(source, out var root) || !IsSafeRelativePath(relativePath)) throw new ArgumentException("Invalid source path.");
        var policy = Policies[source];
        await writer.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var rootPath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(rootPath, relativePath));
            var prefix = rootPath + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException("Path is outside the configured source.");
            var rootAttributes = File.GetAttributes(rootPath);
            if (!rootAttributes.HasFlag(FileAttributes.Directory) || rootAttributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Source root is unavailable.");

            var exists = File.Exists(fullPath);
            if (Directory.Exists(fullPath)) throw new IOException("Directory changes require a source reconciliation.");
            FileInfo? info = null;
            var ext = Path.GetExtension(relativePath).ToLowerInvariant();
            if (exists)
            {
                var attributes = File.GetAttributes(fullPath);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Hidden) ||
                    attributes.HasFlag(FileAttributes.System) || relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(p => !Sources.Allowed(p)))
                    exists = false;
                else info = new FileInfo(fullPath);
            }

            var entryId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source + "\0" + relativePath)));
            var priorDocument = false;
            using (var db = Open())
            {
                using var q = Sql(db, "SELECT 1 FROM docs WHERE source=$source AND path=$path", null, ("$source", source), ("$path", relativePath));
                priorDocument = q.ExecuteScalar() is not null;
            }

            var skipped = exists && info!.Length > policy.MaxFileBytes;
            var supported = exists && policy.ContentExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) && !skipped;
            (Section Part, byte[]? Blob)[]? rows = null;
            string? signature = null;
            if (supported)
            {
                if (!Sources.Safe(rootPath, relativePath, policy.ContentExtensions)) throw new IOException("File failed path safety checks.");
                byte[] bytes;
                await using (var stream = File.OpenRead(fullPath))
                {
                    if (stream.Length > policy.MaxFileBytes) { skipped = true; supported = false; }
                    else
                    {
                        bytes = new byte[stream.Length];
                        await stream.ReadExactlyAsync(bytes, token);
                        if (!Sources.Safe(rootPath, relativePath, policy.ContentExtensions)) throw new IOException("File changed during path safety checks.");
                        signature = Convert.ToHexString(SHA256.HashData(bytes)) + ":v2:" + Model;
                        var parts = extractor.Read(ext, bytes, token)
                            .SelectMany(part => (model?.Split(part.Text, 480) ?? [part.Text]).Select(text => part with { Text = text }))
                            .Take(2001).ToList();
                        if (parts.Count > 2000) throw new InvalidDataException("Section limit.");
                        rows = parts.Select(part =>
                        {
                            token.ThrowIfCancellationRequested();
                            var vector = model?.Embed(part.Text, false);
                            return (part, vector is null ? null : MemoryMarshal.AsBytes(vector.AsSpan()).ToArray());
                        }).ToArray();
                    }
                }
            }

            using var dbWrite = Open();
            using var tx = dbWrite.BeginTransaction();
            if (exists && info is not null)
            {
                using var entry = Sql(dbWrite, """
                    INSERT INTO entries(id,source,path,name,ext,is_directory,size,modified_utc,generation)
                    VALUES($id,$source,$path,$name,$ext,0,$size,$modified,$generation)
                    ON CONFLICT(source,path) DO UPDATE SET name=excluded.name,ext=excluded.ext,is_directory=0,
                      size=excluded.size,modified_utc=excluded.modified_utc,generation=excluded.generation;
                    """, tx, ("$id", entryId), ("$source", source), ("$path", relativePath),
                    ("$name", Path.GetFileName(relativePath)), ("$ext", ext), ("$size", info.Length),
                    ("$modified", info.LastWriteTimeUtc.ToString("O")), ("$generation", "watch:" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                entry.ExecuteNonQuery();
            }
            else
            {
                using var removeEntry = Sql(dbWrite, "DELETE FROM entries WHERE source=$source AND path=$path", tx, ("$source", source), ("$path", relativePath));
                removeEntry.ExecuteNonQuery();
            }

            var updated = 0;
            var removed = 0;
            if (supported && rows is { Length: > 0 } && signature is not null)
            {
                var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source + "\0" + relativePath)));
                using var doc = Sql(dbWrite, "DELETE FROM docs WHERE id=$id; INSERT INTO docs VALUES($id,$source,$path,$ext,$signature,$revision);",
                    tx, ("$id", id), ("$source", source), ("$path", relativePath), ("$ext", ext), ("$signature", signature), ("$revision", Model));
                doc.ExecuteNonQuery();
                foreach (var (part, blob) in rows)
                {
                    using var insert = Sql(dbWrite, """
                        INSERT INTO chunks(doc,body,locator,vector,vector_model,vector_dim) VALUES($id,$text,$locator,$vector,$model,$dimension);
                        INSERT INTO ft(rowid,body,path) VALUES(last_insert_rowid(),$text,$path);
                        """, tx, ("$id", id), ("$text", part.Text), ("$locator", part.Location), ("$vector", blob),
                        ("$model", blob is null ? null : Model), ("$dimension", blob is null ? null : blob.Length / sizeof(float)), ("$path", relativePath));
                    insert.ExecuteNonQuery();
                }
                updated = 1;
            }
            else if (priorDocument)
            {
                using var removeDoc = Sql(dbWrite, "DELETE FROM docs WHERE source=$source AND path=$path", tx, ("$source", source), ("$path", relativePath));
                removeDoc.ExecuteNonQuery();
                removed = 1;
            }
            tx.Commit();
            return new(1, updated, removed, 0, skipped ? 1 : 0, true);
        }
        finally { writer.Release(); }
    }
}
