using System.Security.Cryptography;
using System.Text;

namespace M069.Scratchpad.Sp2;

/// <summary>Poses of every focused case, one line a frame: the comparison of an unchanged and a seamed engine.</summary>
internal static class Control
{
    public static void Write(string output, Action<Session>? setup = null, string name = "control")
    {
        Directory.CreateDirectory(output);
        var text = new StringBuilder();
        foreach (var scenario in Cases.Focused)
        {
            foreach (var reverse in new[] { false, true })
            {
                var run = Harness.Run(scenario, reverseIds: reverse, setup: setup);
                for (var k = 0; k < run.Frames.Count; k++)
                {
                    text.Append(scenario.Name).Append(reverse ? "|r|" : "|f|").Append(k);
                    foreach (var p in run.Frames[k])
                    {
                        text.Append(' ').Append(p.X).Append(',').Append(p.Z).Append(',').Append(p.Context).Append(',')
                            .Append(p.Status).Append(',').Append(p.Reason);
                    }

                    text.Append('\n');
                }
            }
        }

        var bytes = Encoding.UTF8.GetBytes(text.ToString());
        File.WriteAllBytes(Path.Combine(output, $"{name}.txt"), bytes);
        Console.WriteLine($"{name}: {bytes.Length} bytes, sha256 {Convert.ToHexString(SHA256.HashData(bytes))}");
    }
}
