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

    public static void Block(string path, string store, Action<byte[]> change, bool keepChecksum = false)
    {
        using var connection = Sqlite.Open(path, SqliteOpenMode.ReadWrite);
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT b.store, b.block, b.data FROM block b JOIN store s ON s.id = b.store WHERE s.name = $name ORDER BY b.block LIMIT 1";
        read.Parameters.AddWithValue("$name", store);
        long id, block;
        byte[] data;
        using (var reader = read.ExecuteReader())
        {
            reader.Read();
            (id, block, data) = (reader.GetInt64(0), reader.GetInt64(1), reader.GetFieldValue<byte[]>(2));
        }

        var checksum = Format.Crc(data);
        change(data);
        Sqlite.Execute(
            connection,
            "UPDATE block SET data = $data, crc = $crc WHERE store = $store AND block = $block",
            ("$data", data),
            ("$crc", keepChecksum ? checksum : Format.Crc(data)),
            ("$store", id),
            ("$block", block));
    }
}
