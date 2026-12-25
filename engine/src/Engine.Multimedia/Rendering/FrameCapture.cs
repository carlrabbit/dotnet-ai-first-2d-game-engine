using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Rendering;

/// <summary>Writes readback images as ordinary PNG files, singly or as a numbered sequence.</summary>
public static class FrameCapture
{
    public static void Save(RgbaImage image, string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, PngCodec.Encode(image));
    }

    public static string SequencePath(string directory, int index) =>
        Path.Combine(directory, $"frame_{index:D4}.png");
}
