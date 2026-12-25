using Microsoft.Data.Sqlite;

namespace Markio;

internal sealed class DatabaseFailure(int code, string message, Exception? cause = null) : Exception(message, cause)
{
    /// <summary>文件坏了（CORRUPT、NOTADB），只能扔掉重来。</summary>
    public bool IsBroken => code is 11 or 26;

    /// <summary>过一会儿自己会好的（忙着、锁着、没内存、盘满、被打断），重新建也没用。</summary>
    public bool IsPassing => code is 5 or 6 or 7 or 9 or 13;
}

/// <summary>
/// 一个 SQLite 文件。一条一条地用，几个线程同时来就排队。
/// </summary>
/// <remarks>时间存成 UTC 的刻度数，编号存成文字，读回来和存进去的一模一样。</remarks>
internal sealed class Database : IDisposable
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, SqliteCommand> commands = [];
    private readonly string path, schema;
    private readonly int layout;
    private readonly bool isPrecious;
    private readonly Action<Database, int>? migrate;
    private SqliteConnection? connection;
    private int depth;

    /// <summary>落过几次盘。</summary>
    public int Commits { get; private set; }

    /// <summary>里面的都能重新算出来：打不开、坏了、结构变了，一律扔掉重来。</summary>
    public static Database Disposable(string path, int layout, string schema)
    {
        try
        {
            return new Database(path, layout, schema);
        }
        catch (DatabaseFailure)
        {
            Delete(path);
            return new Database(path, layout, schema);
        }
    }

    /// <summary>里面的东西别处没有：坏了先挪到一边留着，再开一个新的。</summary>
    public static Database Precious(string path, int layout, string schema, Action<Database, int>? migrate = null)
    {
        try
        {
            return new Database(path, layout, schema, isPrecious: true, migrate: migrate);
        }
        catch (DatabaseFailure failure) when (failure.IsBroken)
        {
            SetAside(path);
            return new Database(path, layout, schema, isPrecious: true, migrate: migrate);
        }
    }

    public Database(string path, int layout, string schema, bool isPrecious = false, Action<Database, int>? migrate = null)
    {
        (this.path, this.layout, this.schema, this.isPrecious, this.migrate) = (path, layout, schema, isPrecious, migrate);
        try
        {
            Open();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static readonly string[] Parts = ["", "-wal", "-shm"];

    private static void SetAside(string path)
    {
        var mark = Guid.NewGuid().ToString("N")[..8];
        foreach (var part in Parts)
        {
            if (File.Exists(path + part)) File.Move(path + part, $"{path}.坏的-{mark}{part}");
        }
    }

    public static void Delete(string path)
    {
        foreach (var part in Parts)
        {
            if (File.Exists(path + part)) File.Delete(path + part);
        }
    }

    private void Open()
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        // 不留在池子里：关了就要真的放手，不然 Windows 上文件挪不动也删不掉。
        var about = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 5 };
        connection = new SqliteConnection(about.ToString());
        Guarded(connection.Open);
        All("PRAGMA journal_mode = WAL", [], _ => 0);
        Do(isPrecious ? "PRAGMA synchronous = FULL" : "PRAGMA synchronous = NORMAL");
        switch (All("PRAGMA user_version", [], row => row.Int(0))[0])
        {
            case var version when version == layout: break;
            case 0:
                Do("BEGIN IMMEDIATE");
                try
                {
                    Do($"{schema}; PRAGMA user_version = {layout}; COMMIT");
                }
                catch
                {
                    TryRollBack();
                    throw;
                }
                break;
            case var other when other > 0 && other < layout && migrate is not null:
                for (var step = other + 1; step <= layout; step++)
                {
                    Do("BEGIN IMMEDIATE");
                    try
                    {
                        migrate(this, step);
                        Do($"PRAGMA user_version = {step}; COMMIT");
                    }
                    catch
                    {
                        TryRollBack();
                        throw;
                    }
                }
                break;
            case var other: throw new DatabaseFailure(1, $"结构是第 {other} 版，这里只认第 {layout} 版");
        }
    }

    /// <summary>某张表现在有哪些列，供可重入的结构升级检查用。</summary>
    public HashSet<string> TableColumns(string table) =>
        [.. Rows($"PRAGMA table_info({table})", row => row.Text(1))];

    /// <summary>用着用着才发现坏了的，这一次算失败，换上新的给下一次用。</summary>
    private T Healing<T>(Func<T> work)
    {
        lock (gate)
        {
            try
            {
                return work();
            }
            catch (DatabaseFailure failure) when (failure.IsBroken && isPrecious && depth == 0)
            {
                Dispose();
                try
                {
                    SetAside(path);
                    Open();
                }
                catch (Exception error) when (error is DatabaseFailure or IOException or UnauthorizedAccessException)
                {
                    Dispose();
                }
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var command in commands.Values) command.Dispose();
            commands.Clear();
            connection?.Dispose();
            connection = null;
        }
    }

    // 用

    /// <param name="values">依次对应 <c>?1</c>、<c>?2</c>……</param>
    public void Run(string sql, params object?[] values) => Healing(() =>
    {
        var command = Prepared(sql, values);
        if (depth == 0) Commits++;
        return Guarded(command.ExecuteNonQuery);
    });

    public List<T> Rows<T>(string sql, Func<Row, T> map, params object?[] values) => Healing(() => All(sql, values, map));

    public long LastId => Rows("SELECT last_insert_rowid()", row => row.Long(0))[0];

    /// <summary>要么都成，要么都不算。套着用时只算最外面那一层。</summary>
    public T Transaction<T>(Func<T> work) => Healing(() =>
    {
        depth++;
        try
        {
            if (depth > 1) return work();
            Do("BEGIN IMMEDIATE");
            try
            {
                var output = work();
                Do("COMMIT");
                Commits++;
                return output;
            }
            catch
            {
                TryRollBack();
                throw;
            }
        }
        finally
        {
            depth--;
        }
    });

    public void Transaction(Action work) => Transaction(() =>
    {
        work();
        return 0;
    });

    private List<T> All<T>(string sql, object?[] values, Func<Row, T> map)
    {
        var command = Prepared(sql, values);
        using var reader = Guarded(command.ExecuteReader);
        var row = new Row(reader);
        var output = new List<T>();
        while (Guarded(reader.Read)) output.Add(map(row));
        return output;
    }

    private SqliteCommand Prepared(string sql, object?[] values)
    {
        if (!commands.TryGetValue(sql, out var command))
        {
            command = Live.CreateCommand();
            command.CommandText = sql;
            for (var at = 1; at <= values.Length; at++) command.Parameters.Add(new SqliteParameter { ParameterName = $"?{at}" });
            commands.Add(sql, command);
        }
        for (var at = 0; at < values.Length; at++) command.Parameters[at].Value = Plain(values[at]);
        return command;
    }

    private static object Plain(object? value) => value switch
    {
        null => DBNull.Value,
        bool flag => flag ? 1L : 0L,
        DateTimeOffset date => date.UtcTicks,
        Guid id => id.ToString(),
        _ => value,
    };

    private void Do(string sql)
    {
        using var command = Live.CreateCommand();
        command.CommandText = sql;
        Guarded(command.ExecuteNonQuery);
    }

    private void TryRollBack()
    {
        try
        {
            Do("ROLLBACK");
        }
        catch (DatabaseFailure)
        {
            // 出错时它自己可能已经退回去了。
        }
    }

    /// <summary>坏了又换不上新的，或者已经关了。</summary>
    private SqliteConnection Live => connection ?? throw new DatabaseFailure(21, "已经关了");

    private static void Guarded(Action work) => Guarded(() =>
    {
        work();
        return 0;
    });

    private static T Guarded<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (SqliteException error)
        {
            throw new DatabaseFailure(error.SqliteErrorCode, error.Message, error);
        }
    }

    internal readonly struct Row(SqliteDataReader reader)
    {
        public bool IsNull(int at) => reader.IsDBNull(at);
        public int Int(int at) => reader.GetInt32(at);
        public long Long(int at) => reader.GetInt64(at);
        public bool Flag(int at) => reader.GetInt64(at) != 0;
        public string Text(int at) => reader.IsDBNull(at) ? "" : reader.GetString(at);
        public string? Maybe(int at) => reader.IsDBNull(at) ? null : reader.GetString(at);
        public DateTimeOffset? Date(int at) => reader.IsDBNull(at) ? null : new DateTimeOffset(reader.GetInt64(at), TimeSpan.Zero);
        public byte[] Data(int at) => reader.IsDBNull(at) ? [] : reader.GetFieldValue<byte[]>(at);
        public Guid? Id(int at) => Guid.TryParse(Text(at), out var id) ? id : null;
    }
}
