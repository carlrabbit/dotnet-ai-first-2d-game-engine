using System.Buffers.Binary;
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
    /// <summary>Reads the header only; the content is checked by a load.</summary>
    public static SavedFile Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Read(path).File;
    }

    /// <summary>
    /// The recovery files of sessions that did not end, newest first. A file a running session holds is left
    /// out, and one without a consistent point is deleted.
    /// </summary>
    public static IReadOnlyList<SavedFile> FindRecovery(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        List<SavedFile> found = [];
        if (!Directory.Exists(directory))
        {
            return found;
        }

        foreach (var path in Directory.GetFiles(System.IO.Path.GetFullPath(directory), "*.recovery"))
        {
            var (file, hasNoPoint) = Read(path);
            if (hasNoPoint)
            {
                TryDelete(path);
            }
            else if (file.Problem?.Code is not ("file.locked" or "file.missing"))
            {
                found.Add(file);
            }
        }

        return [.. found.OrderByDescending(f => f.Written).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    /// <summary>Removes the file, and what SQLite keeps beside it.</summary>
    public void Delete() => WorkingFile.Delete(Path);

    internal static PersistenceIssue Failure(SqliteException exception) => exception.SqliteErrorCode switch
    {
        5 or 6 => new("file.locked", "A running session holds the file."),
        26 => new("file.format", "The file is not a save."),
        _ => new("file.damaged", exception.Message),
    };

    private static void TryDelete(string path)
    {
        try
        {
            WorkingFile.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Someone holds it after all.
        }
    }

    private static (SavedFile File, bool HasNoPoint) Read(string path)
    {
        SavedFile Broken(PersistenceIssue problem) => new(path, default, default, "", "", problem);

        if (!File.Exists(path))
        {
            return (Broken(new("file.missing", $"'{path}' does not exist.")), false);
        }

        try
        {
            using var connection = Sqlite.Open(path, SqliteOpenMode.ReadOnly);

            // A session that was killed while it created its file left no table at all.
            if (Sqlite.Scalar(connection, "SELECT count(*) FROM sqlite_schema") is 0L)
            {
                return (Broken(new("file.damaged", "The file is empty.")), true);
            }

            var meta = SaveContent.ReadMeta(connection);
            if (meta.GetValueOrDefault("format") is not Format.Version)
            {
                return (Broken(new("file.format", "The file is not a save of a known format.")), false);
            }

            if (meta.GetValueOrDefault("point") is not long)
            {
                return (Broken(new("file.damaged", "The file holds no consistent point.")), true);
            }

            return (new(
                path,
                new SimulationInstant((long)meta["now"]),
                new DateTimeOffset((long)meta["written"], TimeSpan.Zero),
                (string)meta["build"],
                (string)meta["settings"],
                null), false);
        }
        catch (SqliteException exception)
        {
            return (Broken(Failure(exception)), false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidCastException or ArgumentException)
        {
            return (Broken(new("file.damaged", exception.Message)), false);
        }
    }
}

internal sealed record SavedStore(int Id, string Name, StoreKind Kind, string Layout)
{
    public int Shift { get; } = Format.Head(Layout).Shift;

    public int RowSize { get; } = Format.Head(Layout).Row;

    /// <summary>The blocks of the last consistent point, by block number.</summary>
    public List<(int Block, byte[] Data)> Blocks { get; } = [];

    public int Rows => Blocks.Sum(b => BinaryPrimitives.ReadInt32LittleEndian(b.Data));
}

/// <summary>Everything a file holds of its last consistent point, read and checksummed.</summary>
internal sealed class SaveContent
{
    public required SimulationInstant Now { get; init; }

    public required Dictionary<string, object> Meta { get; init; }

    public required Dictionary<int, SavedStore> Stores { get; init; }

    public required Dictionary<string, Dictionary<int, (string Name, string Fact)>> Lists { get; init; }

    public required byte[] Periodic { get; init; }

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
    public static SaveContent? Read(string path, List<PersistenceIssue> issues)
    {
        SaveContent? Refuse(string code, string message)
        {
            issues.Add(new(code, message));
            return null;
        }

        if (!File.Exists(path))
        {
            return Refuse("file.missing", $"'{path}' does not exist.");
        }

        try
        {
            using var connection = Sqlite.Open(path, SqliteOpenMode.ReadOnly);
            if (Sqlite.Scalar(connection, "PRAGMA integrity_check") as string != "ok")
            {
                return Refuse("file.damaged", "The file is not an intact database.");
            }

            var meta = ReadMeta(connection);
            if (meta.GetValueOrDefault("format") is not Format.Version)
            {
                return Refuse("file.format", "The file is not a save of a known format.");
            }

            if (meta.GetValueOrDefault("point") is not long point)
            {
                return Refuse("file.damaged", "The file holds no consistent point.");
            }

            var stores = new Dictionary<int, SavedStore>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id, name, kind, layout FROM store";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    stores.Add(reader.GetInt32(0), new(
                        reader.GetInt32(0), reader.GetString(1), Enum.Parse<StoreKind>(reader.GetString(2)), reader.GetString(3)));
                }
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT store, block, crc, data FROM block WHERE point <= $point ORDER BY store, block";
                command.Parameters.AddWithValue("$point", point);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var data = reader.GetFieldValue<byte[]>(3);
                    if (Format.Crc(data) != reader.GetInt64(2) || data.Length < 4)
                    {
                        return Refuse("file.damaged", "A block has the wrong checksum.");
                    }

                    stores[reader.GetInt32(0)].Blocks.Add((reader.GetInt32(1), data));
                }
            }

            var lists = new Dictionary<string, Dictionary<int, (string, string)>>(StringComparer.Ordinal);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT list, number, name, fact FROM name";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!lists.TryGetValue(reader.GetString(0), out var list))
                    {
                        lists.Add(reader.GetString(0), list = []);
                    }

                    list[reader.GetInt32(1)] = (reader.GetString(2), reader.GetString(3));
                }
            }

            byte[] periodic;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT crc, data FROM section WHERE name = 'periodic' AND point <= $point";
                command.Parameters.AddWithValue("$point", point);
                using var reader = command.ExecuteReader();
                if (!reader.Read())
                {
                    return Refuse("file.damaged", "The periodic schedules are missing.");
                }

                periodic = reader.GetFieldValue<byte[]>(1);
                if (Format.Crc(periodic) != reader.GetInt64(0))
                {
                    return Refuse("file.damaged", "The periodic schedules have the wrong checksum.");
                }
            }

            return new()
            {
                Now = new((long)meta["now"]),
                Meta = meta,
                Stores = stores,
                Lists = lists,
                Periodic = periodic,
            };
        }
        catch (SqliteException exception)
        {
            issues.Add(SavedFile.Failure(exception));
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or KeyNotFoundException
            or InvalidCastException or ArgumentException or FormatException or IndexOutOfRangeException)
        {
            return Refuse("file.damaged", exception.Message);
        }
    }
}
