using System.Diagnostics;

namespace Engine.Persistence.Tests;

/// <summary>
/// Runs a scenario in another process of this test program, which the crash tests can kill and the identity
/// tests need so that both sides number their worlds alike.
/// </summary>
internal static class ChildProcess
{
    public const string Scenario = "PERSISTENCE_CHILD_SCENARIO";
    public const string Directory = "PERSISTENCE_CHILD_DIRECTORY";

    public static Process Start(string scenario, string directory)
    {
        var host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(ChildProcess).Assembly.Location);
        }

        start.ArgumentList.Add("--treenode-filter");
        start.ArgumentList.Add("/*/*/ChildEntry/*");
        start.Environment[Scenario] = scenario;
        start.Environment[Directory] = directory;
        var process = Process.Start(start)!;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Runs a scenario to its end.</summary>
    public static void Run(string scenario, string directory, int seconds = 60)
    {
        using var process = Start(scenario, directory);
        if (!process.WaitForExit(TimeSpan.FromSeconds(seconds)))
        {
            process.Kill();
            throw new InvalidOperationException($"'{scenario}' did not end.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"'{scenario}' failed with {process.ExitCode}.");
        }
    }

    /// <summary>Starts a scenario that stays alive, waits until it says it is ready and kills it.</summary>
    public static void RunAndKill(string scenario, string directory)
    {
        using var process = Start(scenario, directory);
        try
        {
            var ready = Path.Combine(directory, "ready");
            var waited = Stopwatch.StartNew();
            while (!File.Exists(ready))
            {
                if (process.HasExited || waited.Elapsed > TimeSpan.FromSeconds(60))
                {
                    throw new InvalidOperationException($"'{scenario}' did not become ready.");
                }

                Thread.Sleep(10);
            }
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    /// <summary>Told by a scenario that it is where it should be killed; does not return.</summary>
    public static void Ready(string directory)
    {
        File.WriteAllText(Path.Combine(directory, "ready"), "ready");
        Thread.Sleep(TimeSpan.FromSeconds(90));
        Environment.Exit(3);
    }
}
