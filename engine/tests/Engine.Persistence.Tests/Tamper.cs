using Microsoft.Data.Sqlite;

namespace Engine.Persistence.Tests;

/// <summary>Changes a file behind the back of persistence.</summary>
internal static class Tamper
{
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
