using Engine.Simulation;
using Microsoft.Data.Sqlite;

namespace Engine.Persistence;

/// <summary>A save or a recovery file as its header describes it.</summary>
/// <param name="Instant">The simulated moment it shows.</param>
/// <param name="Written">When that point was written.</param>
/// <param name="Problem">Why it cannot be read; the other values are then empty.</param>
public sealed record SavedFile(
    string Path, SimulationInstant Instant, DateTimeOffset Written, string Build, string Settings, PersistenceIssue? Problem)
{
    private const string RecoveryExtension = ".recovery";

    /// <summary>Which session wrote it and which point it held when inspected.</summary>
    internal string? Session { get; private init; }

    internal long Point { get; private init; }

    internal static bool IsRecovery(string path) => path.EndsWith(RecoveryExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the header only; the content is checked by a load. Changes and deletes nothing.</summary>
    public static SavedFile Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!IsRecovery(path) || !File.Exists(path))
        {
            return Read(path);
        }

        var lease = Lease.TryAcquire(path);
        if (lease is null)
        {
            return Broken(path, new("file.locked", "A running session holds the file."));
        }

        try
        {
            return Read(path);
        }
        finally
        {
            Release(lease);
        }
    }

    internal static SavedFile Inspect(string path, Lease held) => Read(path);

    /// <summary>
    /// The recovery files of sessions that did not end, newest first. A file a running session holds is left
    /// out. One without a committed point is left out too, unless asked for. Nothing is deleted.
    /// </summary>
    public static IReadOnlyList<SavedFile> FindRecovery(string directory, bool includeIncomplete = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        List<SavedFile> found = [];
        if (!Directory.Exists(directory))
        {
            return found;
        }

        foreach (var path in Directory.GetFiles(System.IO.Path.GetFullPath(directory), "*" + RecoveryExtension))
        {
            if (!IsRecovery(path))
            {
                continue;
            }

            var file = Inspect(path);
            if (file.Problem?.Code is "file.locked" or "file.missing" ||
                (file.Problem?.Code == "file.incomplete" && !includeIncomplete))
            {
                continue;
            }

            found.Add(file);
        }

        return [.. found.OrderByDescending(f => f.Written).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Removes the file and what SQLite keeps beside it: how a player declines a recovery. Refused for a file a
    /// running session holds, and for a recovery file that is no longer the one that was inspected.
    /// </summary>
    public void Delete()
    {
        if (!IsRecovery(Path))
        {
            WorkingFile.Delete(Path);
            return;
        }

        var lease = Lease.TryAcquire(Path)
            ?? throw new PersistenceException("file.locked", "A running session holds the file.");
        var removed = false;
        try
        {
            if (File.Exists(Path))
            {
                var now = Read(Path);
                if (now.Session != Session || now.Point != Point)
                {
                    throw new PersistenceException("file.changed", $"'{Path}' is no longer the file that was inspected.");
                }

                WorkingFile.Delete(Path);
            }

            removed = true;
        }
        finally
        {
            if (removed)
            {
                lease.Remove();
            }
            else
            {
                Release(lease);
            }
        }
    }

    internal static PersistenceIssue Failure(SqliteException exception) => exception.SqliteErrorCode switch
    {
        5 or 6 => new("file.locked", "A running session holds the file."),
        26 => new("file.format", "The file is not a save."),
        _ => new("file.damaged", exception.Message),
    };

    // A lease file that only this look created goes again.
    internal static void Release(Lease lease)
    {
        if (lease.Existed)
        {
            lease.Dispose();
        }
        else
        {
            lease.Remove();
        }
    }

    private static SavedFile Broken(string path, PersistenceIssue problem) => new(path, default, default, "", "", problem);

    private static SavedFile Read(string path)
    {
        if (!File.Exists(path))
        {
            return Broken(path, new("file.missing", $"'{path}' does not exist."));
        }

        try
        {
            using var connection = Sqlite.Open(path, SqliteOpenMode.ReadOnly);

            // A session that was killed while it created its file left no table at all.
            if (Sqlite.Scalar(connection, "SELECT count(*) FROM sqlite_schema") is 0L)
            {
                return Broken(path, new("file.incomplete", "The file is empty."));
            }

            var meta = SaveContent.ReadMeta(connection);
            if (meta.GetValueOrDefault("format") is not Format.Version)
            {
                return Broken(path, new("file.format", "The file is not a save of a known format."));
            }

            var session = meta.GetValueOrDefault("session") as string;
            if (meta.GetValueOrDefault("point") is not long point)
            {
                return Broken(path, new("file.incomplete", "The file holds no committed point.")) with { Session = session };
            }

            return new(
                path,
                new SimulationInstant((long)meta["now"]),
                new DateTimeOffset((long)meta["written"], TimeSpan.Zero),
                (string)meta["build"],
                (string)meta["settings"],
                null)
            {
                Session = session,
                Point = point,
            };
        }
        catch (SqliteException exception)
        {
            return Broken(path, Failure(exception));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidCastException or ArgumentException)
        {
            return Broken(path, new("file.damaged", exception.Message));
        }
    }
}

internal sealed record SavedStore(int Id, string Name, StoreKind Kind, string Layout)
{
    /// <summary>Its records in the file.</summary>
    public int Rows { get; set; }
}

/// <summary>
/// A file opened for a load, inside one read transaction. The header is read and every record checksummed; the
/// records themselves are read as they are needed.
/// </summary>
internal sealed class SaveContent : IDisposable
{
    private readonly SqliteConnection _connection;

    private SaveContent(SqliteConnection connection) => _connection = connection;

    public SimulationInstant Now { get; private set; }

    public Dictionary<string, object> Meta { get; private set; } = [];

    public Dictionary<int, SavedStore> Stores { get; } = [];

    public Dictionary<string, Dictionary<int, (string Name, string Fact)>> Lists { get; } = new(StringComparer.Ordinal);

    public byte[] Periodic { get; private set; } = [];

    public void Dispose() => _connection.Dispose();

    /// <summary>The records of one store by key: key, then payload.</summary>
    public Statement Records(SavedStore store)
    {
        var statement = new Statement(_connection, "SELECT record_key, payload FROM record WHERE store_id = ?1 ORDER BY record_key");
        statement.Bind(1, store.Id);
        return statement;
    }

    public static Dictionary<string, object> ReadMeta(SqliteConnection connection)
    {
        var meta = new Dictionary<string, object>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM meta";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            meta[reader.GetString(0)] = reader.GetValue(1);
        }

        return meta;
    }

    /// <summary>The content, or null with the reason added to the issues.</summary>
    public static SaveContent? Open(string path, List<PersistenceIssue> issues)
    {
        if (!File.Exists(path))
        {
            issues.Add(new("file.missing", $"'{path}' does not exist."));
            return null;
        }

        SqliteConnection? connection = null;
        try
        {
            connection = Sqlite.Open(path, SqliteOpenMode.ReadOnly);

            // One read transaction: what is checked here is what is decoded later.
            Sqlite.Execute(connection, "BEGIN");
            var content = new SaveContent(connection);
            if (content.Read() is { } refused)
            {
                issues.Add(refused);
                connection.Dispose();
                return null;
            }

            return content;
        }
        catch (SqliteException exception)
        {
            issues.Add(SavedFile.Failure(exception));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or KeyNotFoundException
            or InvalidCastException or ArgumentException or FormatException or OverflowException)
        {
            issues.Add(new("file.damaged", exception.Message));
        }

        connection?.Dispose();
        return null;
    }

    private PersistenceIssue? Read()
    {
        static PersistenceIssue Damaged(string message) => new("file.damaged", message);

        if (Sqlite.Scalar(_connection, "PRAGMA integrity_check") as string != "ok")
        {
            return Damaged("The file is not an intact database.");
        }

        Meta = ReadMeta(_connection);
        if (Meta.GetValueOrDefault("format") is not Format.Version)
        {
            return new("file.format", "The file is not a save of a known format.");
        }

        if (Meta.GetValueOrDefault("point") is not (long and > 0) || Meta.GetValueOrDefault("now") is not long now || now < 0)
        {
            return Damaged("The file holds no committed point.");
        }

        Now = new(now);
        var names = new HashSet<string>(StringComparer.Ordinal);
        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "SELECT id, name, kind, layout FROM store";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                var name = reader.GetString(1);
                if (!Enum.TryParse<StoreKind>(reader.GetString(2), out var kind) || !Enum.IsDefined(kind) ||
                    !names.Add(name) || !Stores.TryAdd(id, new(id, name, kind, reader.GetString(3))))
                {
                    return Damaged($"The store table has a wrong or repeated entry for '{name}'.");
                }
            }
        }

        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "SELECT list, number, name, fact FROM name";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!Lists.TryGetValue(reader.GetString(0), out var list))
                {
                    Lists.Add(reader.GetString(0), list = []);
                }

                if (!list.TryAdd(reader.GetInt32(1), (reader.GetString(2), reader.GetString(3))))
                {
                    return Damaged($"The list '{reader.GetString(0)}' names a number twice.");
                }
            }
        }

        using (var periodic = new Statement(_connection, "SELECT crc, data FROM section WHERE name = 'periodic'"))
        {
            if (!periodic.Step() || !periodic.IsBlob(1))
            {
                return Damaged("The periodic schedules are missing.");
            }

            Periodic = periodic.Blob(1).ToArray();
            if (Format.Crc(Periodic) != periodic.Integer(0))
            {
                return Damaged("The periodic schedules have the wrong checksum.");
            }
        }

        using var records = new Statement(_connection, "SELECT store_id, record_key, crc, payload FROM record");
        while (records.Step())
        {
            if (!records.IsInteger(0) || !records.IsInteger(1) || !records.IsBlob(3))
            {
                return Damaged("A record has a column of the wrong type.");
            }

            long store = records.Integer(0), key = records.Integer(1);
            if (store is < 0 or > int.MaxValue || !Stores.TryGetValue((int)store, out var saved) ||
                key is < 0 or >= int.MaxValue)
            {
                return Damaged("A record belongs to no store or has an impossible key.");
            }

            if (Format.Crc((int)store, (int)key, records.Blob(3)) != records.Integer(2))
            {
                return Damaged($"A record of '{saved.Name}' has the wrong checksum.");
            }

            saved.Rows++;
        }

        return null;
    }
}
