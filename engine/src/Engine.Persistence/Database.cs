using System.Runtime.InteropServices;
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

            // A file another session holds is refused, not waited for.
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
/// A statement prepared once. Running it allocates nothing, which <see cref="SqliteCommand"/> does not offer,
/// and it takes a blob of any length from a span.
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
        Check(raw.sqlite3_bind_blob(_statement, index, value));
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

/// <summary>The working file of a session. Pending blocks carry the point after the last consistent one.</summary>
internal sealed class WorkingFile : IDisposable
{
    public const string Schema = """
        CREATE TABLE meta    (key TEXT PRIMARY KEY, value);
        CREATE TABLE store   (id INTEGER PRIMARY KEY, name TEXT UNIQUE, kind TEXT, layout TEXT);
        CREATE TABLE name    (list TEXT, number INTEGER, name TEXT, fact TEXT, PRIMARY KEY (list, number));
        CREATE TABLE block   (store INTEGER, block INTEGER, point INTEGER, crc INTEGER, data BLOB,
                              PRIMARY KEY (store, block, point));
        CREATE TABLE section (name TEXT, point INTEGER, crc INTEGER, data BLOB, PRIMARY KEY (name, point));
        """;

    private readonly Statement _begin;
    private readonly Statement _commit;
    private readonly Statement _rollback;
    private readonly Statement _putBlock;
    private readonly Statement _dropOlder;
    private readonly Statement _dropBlock;
    private readonly Statement _putSection;
    private readonly Statement _dropSections;
    private readonly Statement _putPoint;
    private readonly Statement _putNow;
    private readonly Statement _putWritten;
    private readonly Statement _putName;

    public WorkingFile(string path)
    {
        Path = path;
        Connection = Sqlite.Open(path, SqliteOpenMode.ReadWriteCreate);
        try
        {
            Sqlite.Execute(Connection, "PRAGMA locking_mode=EXCLUSIVE");
            Sqlite.Execute(Connection, "PRAGMA journal_mode=WAL");
            Sqlite.Execute(Connection, "PRAGMA synchronous=NORMAL");
            Sqlite.Execute(Connection, "PRAGMA cache_size=-2000");
            Sqlite.Execute(Connection, Schema);
            _begin = new(Connection, "BEGIN IMMEDIATE");
            _commit = new(Connection, "COMMIT");
            _rollback = new(Connection, "ROLLBACK");
            _putBlock = new(Connection, "INSERT OR REPLACE INTO block (store, block, point, crc, data) VALUES (?1, ?2, ?3, ?4, ?5)");
            _dropOlder = new(Connection, "DELETE FROM block WHERE store = ?1 AND block = ?2 AND point < ?3");
            _dropBlock = new(Connection, "DELETE FROM block WHERE store = ?1 AND block = ?2 AND point = ?3");
            _putSection = new(Connection, "INSERT OR REPLACE INTO section (name, point, crc, data) VALUES ('periodic', ?1, ?2, ?3)");
            _dropSections = new(Connection, "DELETE FROM section WHERE point < ?1");
            _putPoint = new(Connection, "INSERT OR REPLACE INTO meta (key, value) VALUES ('point', ?1)");
            _putNow = new(Connection, "INSERT OR REPLACE INTO meta (key, value) VALUES ('now', ?1)");
            _putWritten = new(Connection, "INSERT OR REPLACE INTO meta (key, value) VALUES ('written', ?1)");
            _putName = new(Connection, "INSERT OR REPLACE INTO name (list, number, name, fact) VALUES (?1, ?2, ?3, ?4)");
        }
        catch
        {
            Connection.Dispose();
            throw;
        }
    }

    public string Path { get; }

    public SqliteConnection Connection { get; }

    public void Begin() => _begin.Run();

    public void Commit() => _commit.Run();

    public void Rollback()
    {
        // A failed statement may have ended the transaction already.
        if (raw.sqlite3_get_autocommit(Connection.Handle!) == 0)
        {
            _rollback.Run();
        }
    }

    public void PutBlock(int store, int block, long point, ReadOnlySpan<byte> data) =>
        _putBlock.Bind(1, store).Bind(2, block).Bind(3, point).Bind(4, Format.Crc(data)).Bind(5, data).Run();

    /// <summary>Makes a pending block current: what it replaces goes, and so does a block without rows.</summary>
    public void Settle(int store, int block, long point, bool empty)
    {
        _dropOlder.Bind(1, store).Bind(2, block).Bind(3, point).Run();
        if (empty)
        {
            _dropBlock.Bind(1, store).Bind(2, block).Bind(3, point).Run();
        }
    }

    public void PutPoint(long point, long now, ReadOnlySpan<byte> periodic)
    {
        _putSection.Bind(1, point).Bind(2, Format.Crc(periodic)).Bind(3, periodic).Run();
        _dropSections.Bind(1, point).Run();
        _putNow.Bind(1, now).Run();
        _putWritten.Bind(1, DateTime.UtcNow.Ticks).Run();
        _putPoint.Bind(1, point).Run();
    }

    public void PutName(string list, int number, string name, string fact) =>
        _putName.Bind(1, list).Bind(2, number).Bind(3, name).Bind(4, fact).Run();

    public void Dispose()
    {
        foreach (var statement in (ReadOnlySpan<Statement>)
            [_begin, _commit, _rollback, _putBlock, _dropOlder, _dropBlock, _putSection, _dropSections, _putPoint, _putNow, _putWritten, _putName])
        {
            statement.Dispose();
        }

        Connection.Dispose();
    }

    /// <summary>Removes a file of a session with the files SQLite puts beside it.</summary>
    public static void Delete(string path)
    {
        File.Delete(path);
        File.Delete(path + "-wal");
        File.Delete(path + "-shm");
        File.Delete(path + "-journal");
    }
}

internal static class AtomicFile
{
    private const int ReplaceExisting = 1;
    private const int WriteThrough = 8;

    /// <summary>Renames over an existing file and writes the rename through.</summary>
    public static void Replace(string from, string to)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.Move(from, to, overwrite: true);
        }
        else if (!MoveFileExW(from, to, ReplaceExisting | WriteThrough))
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"'{to}' could not be replaced: {Marshal.GetPInvokeErrorMessage(error)} ({error}).");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool MoveFileExW(string existing, string replacement, int flags);
}
