using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace M069.Scratchpad;

internal static class Evidence
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static void Run(string mode, string output, string sha)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Directory.CreateDirectory(output);
        var traces = new List<Trace>();
        var results = mode switch
        {
            "simulate" => Experiments.Simulate(traces),
            "guidance" => Guidance.Run(traces),
            _ => Scaling.Run(),
        };
        var header = new
        {
            sourceRevision = sha,
            mode,
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            processors = Environment.ProcessorCount,
            serverGc = System.Runtime.GCSettings.IsServerGC,
            host = "shared developer machine; timings indicative only",
        };
        File.WriteAllText(Path.Combine(output, $"{mode}.json"), JsonSerializer.Serialize(new { header, results }, Json));
        if (traces.Count > 0)
        {
            Replay.Write(Path.Combine(output, $"replay-{mode}.html"), traces);
            File.WriteAllText(
                Path.Combine(output, $"traces-{mode}.jsonl"),
                string.Join("\n", traces.Select(t => JsonSerializer.Serialize(t, new JsonSerializerOptions(Json) { WriteIndented = false }))));
        }

        Console.WriteLine($"wrote {mode}: {traces.Count} replay(s) to {output}");
    }
}
