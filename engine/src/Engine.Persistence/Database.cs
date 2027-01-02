using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Engine.Persistence;

/// <summary>One open SQLite file.</summary>
internal static class Sqlite
{
    public static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        // Without a pool, closing releases the file and its lock at once.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,

            // A file another connection holds is refused, not waited for.
            DefaultTimeout = 1,
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}

/// <summary>
/// A statement prepared once. Running it and reading its rows allocates nothing, which
/// <see cref="SqliteCommand"/> does not offer, and blobs pass as spans.
/// </summary>
internal sealed class Statement : IDisposable
{
    private readonly sqlite3 _database;
    private readonly sqlite3_stmt _statement;

    public Statement(SqliteConnection connection, string sql)
    {
        _database = connection.Handle!;
        Check(raw.sqlite3_prepare_v2(_database, sql, out _statement));
    }

    public Statement Bind(int index, long value)
    {
        Check(raw.sqlite3_bind_int64(_statement, index, value));
        return this;
    }

    public Statement Bind(int index, ReadOnlySpan<byte> value)
    {
        // An empty span must stay an empty blob and not become NULL.
        Check(value.IsEmpty
            ? raw.sqlite3_bind_zeroblob(_statement, index, 0)
            : raw.sqlite3_bind_blob(_statement, index, value));
        return this;
    }

    public Statement Bind(int index, string value)
    {
        Check(raw.sqlite3_bind_text(_statement, index, value));
        return this;
    }

    public void Run()
    {
        var result = raw.sqlite3_step(_statement);
        raw.sqlite3_reset(_statement);
        if (result != raw.SQLITE_DONE && result != raw.SQLITE_ROW)
        {
            Fail(result);
        }
    }

    /// <summary>Whether there is a next row; its columns are valid until the next call.</summary>
    public bool Step()
    {
        var result = raw.sqlite3_step(_statement);
        if (result == raw.SQLITE_ROW)
        {
            return true;
        }

        raw.sqlite3_reset(_statement);
        if (result != raw.SQLITE_DONE)
        {
            Fail(result);
        }

        return false;
    }

    public bool IsInteger(int column) => raw.sqlite3_column_type(_statement, column) == raw.SQLITE_INTEGER;

    public bool IsBlob(int column) => raw.sqlite3_column_type(_statement, column) == raw.SQLITE_BLOB;

    public long Integer(int column) => raw.sqlite3_column_int64(_statement, column);

    public ReadOnlySpan<byte> Blob(int column) => raw.sqlite3_column_blob(_statement, column);

    public void Dispose() => _statement.Dispose();

    private void Check(int result)
    {
        if (result != raw.SQLITE_OK)
        {
            Fail(result);
        }
    }

    private void Fail(int result) =>
        throw new SqliteException($"SQLite error {result}: '{raw.sqlite3_errmsg(_database).utf8_to_string()}'.", result);
}

/// <summary>The recovery database of a session: one row for each logical record of the last committed point.</summary>
internal sealed class WorkingFile : IDisposable
{
    public const string Schema = """
        CREATE TABLE meta    (key TEXT PRIMARY KEY, value);
        CREATE TABLE store   (id INTEGER PRIMARY KEY, name TEXT UNIQUE, kind TEXT, layout TEXT);
        CREATE TABLE name    (list TEXT, number INTEGER, name TEXT, fact TEXT, PRIMARY KEY (list, number));
        CREATE TABLE record  (store_id INTEGER, record_key INTEGER, crc INTEGER, payload BLOB,
                              PRIMARY KEY (store_id, record_key)) WITHOUT ROWID;
        CREATE TABLE section (name TEXT PRIMARY KEY, crc INTEGER, data BLOB);
        """;

    private readonly List<Statement> _statements = [];
    private Statement _begin = null!;
    private Statement _commit = null!;
    private Statement _rollback = null!;
    private Statement _put = null!;
    private Statement _delete = null!;
    private Statement _putSection = null!;
    private Statement _putPoint = null!;
    private Statement _putNow = null!;
    private Statement _putWritten = null!;
    private Statement _putName = null!;

    public WorkingFile(string path)
    {
        Path = path;
        Open(create: true);
    }

    public string Path { get; }

    public SqliteConnection Connection { get; private set; } = null!;

    public bool InTransaction => raw.sqlite3_get_autocommit(Connection.Handle!) == 0;

    /// <summary>Opens the database again after an outcome that left the connection unusable.</summary>
    public void Reopen()
    {
        Close();
        Open(create: false);
    }

    /// <summary>The committed point; 0 before the first.</summary>
    public long Point() => Sqlite.Scalar(Connection, "SELECT value FROM meta WHERE key = 'point'") as long? ?? 0;

    public void Begin() => _begin.Run();

    public void Commit() => _commit.Run();

    public void Rollback()
    {
        // A failed statement may have ended the transaction already.
        if (InTransaction)
        {
            _rollback.Run();
        }
    }

    public void Put(int store, int key, long crc, ReadOnlySpan<byte> payload) =>
        _put.Bind(1, store).Bind(2, key).Bind(3, crc).Bind(4, payload).Run();

    public void Delete(int store, int key) => _delete.Bind(1, store).Bind(2, key).Run();

    public void PutName(string list, int number, string name, string fact) =>
        _putName.Bind(1, list).Bind(2, number).Bind(3, name).Bind(4, fact).Run();

    public void PutPoint(long point, long now, ReadOnlySpan<byte> periodic)
    {
        _putSection.Bind(1, Format.Crc(periodic)).Bind(2, periodic).Run();
        _putNow.Bind(1, now).Run();
        _putWritten.Bind(1, DateTime.UtcNow.Ticks).Run();
        _putPoint.Bind(1, point).Run();
    }

    public void Dispose() => Close();

    /// <summary>Removes a database with the files SQLite puts beside it.</summary>
    public static void Delete(string path)
    {
        File.Delete(path);
        File.Delete(path + "-wal");
        File.Delete(path + "-shm");
        File.Delete(path + "-journal");
    }

    private void Open(bool create)
    {
        Connection = Sqlite.Open(Path, create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite);
        try
        {
            Sqlite.Execute(Connection, "PRAGMA locking_mode=EXCLUSIVE");
            Sqlite.Execute(Connection, "PRAGMA journal_mode=WAL");
            Sqlite.Execute(Connection, "PRAGMA synchronous=NORMAL");
            Sqlite.Execute(Connection, "PRAGMA cache_size=-2000");
            if (create)
            {
                Sqlite.Execute(Connection, Schema);
            }

            _begin = Prepare("BEGIN IMMEDIATE");
            _commit = Prepare("COMMIT");
            _rollback = Prepare("ROLLBACK");
            _put = Prepare(
                "INSERT INTO record (store_id, record_key, crc, payload) VALUES (?1, ?2, ?3, ?4) " +
                "ON CONFLICT (store_id, record_key) DO UPDATE SET crc = excluded.crc, payload = excluded.payload");
            _delete = Prepare("DELETE FROM record WHERE store_id = ?1 AND record_key = ?2");
            _putSection = Prepare("INSERT OR REPLACE INTO section (name, crc, data) VALUES ('periodic', ?1, ?2)");
            _putPoint = Prepare("INSERT OR REPLACE INTO meta (key, value) VALUES ('point', ?1)");
            _putNow = Prepare("INSERT OR REPLACE INTO meta (key, value) VALUES ('now', ?1)");
            _putWritten = Prepare("INSERT OR REPLACE INTO meta (key, value) VALUES ('written', ?1)");
            _putName = Prepare("INSERT OR REPLACE INTO name (list, number, name, fact) VALUES (?1, ?2, ?3, ?4)");
        }
        catch
        {
            Close();
            throw;
        }
    }

    private Statement Prepare(string sql)
    {
        var statement = new Statement(Connection, sql);
        _statements.Add(statement);
        return statement;
    }

    private void Close()
    {
        foreach (var statement in _statements)
        {
            statement.Dispose();
        }

        _statements.Clear();
        Connection.Dispose();
    }
}
