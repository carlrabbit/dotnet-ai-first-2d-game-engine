using Microsoft.Data.Sqlite;

namespace Engine.Persistence.Tests;

/// <summary>Changes a file behind the back of persistence.</summary>
internal static class Tamper
{
    /// <summary>Exchanges the names of two numbers of a list, as a build that lists them in another order writes it.</summary>
    public static void SwapNames(string path, string list, string first, string second)
    {
        using var connection = Sqlite.Open(path, SqliteOpenMode.ReadWrite);
        Sqlite.Execute(
            connection,
            "UPDATE name SET name = CASE name WHEN $first THEN $second ELSE $first END WHERE list = $list AND name IN ($first, $second)",
            ("$list", list),
            ("$first", first),
            ("$second", second));
    }

    /// <summary>Changes the first record of a store, with its checksum unless it is kept as it was.</summary>
    public static void Record(string path, string store, Func<byte[], byte[]> change, bool keepChecksum = false)
    {
        using var connection = Sqlite.Open(path, SqliteOpenMode.ReadWrite);
        using var read = connection.CreateCommand();
        read.CommandText =
            "SELECT r.store_id, r.record_key, r.payload FROM record r JOIN store s ON s.id = r.store_id " +
            "WHERE s.name = $name ORDER BY r.record_key LIMIT 1";
        read.Parameters.AddWithValue("$name", store);
        int id, key;
        byte[] data;
        using (var reader = read.ExecuteReader())
        {
            if (!reader.Read())
            {
                throw new InvalidOperationException($"'{store}' has no record.");
            }

            (id, key, data) = (reader.GetInt32(0), reader.GetInt32(1), reader.GetFieldValue<byte[]>(2));
        }

        var checksum = Format.Crc(id, key, data);
        var changed = change(data);
        Sqlite.Execute(
            connection,
            "UPDATE record SET payload = $data, crc = $crc WHERE store_id = $store AND record_key = $key",
            ("$data", changed),
            ("$crc", keepChecksum ? checksum : Format.Crc(id, key, changed)),
            ("$store", id),
            ("$key", key));
    }

    public static void Execute(string path, string sql, params (string Name, object Value)[] values)
    {
        using var connection = Sqlite.Open(path, SqliteOpenMode.ReadWrite);
        Sqlite.Execute(connection, sql, values);
    }
}
