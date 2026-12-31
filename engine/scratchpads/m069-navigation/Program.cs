using M069.Scratchpad;

var (mode, output) = (args.Length > 0 ? args[0] : "", Option("--out"));
if (mode == "bench")
{
    BenchmarkDotNet.Running.BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args[1..]);
    return 0;
}

if (output is null || mode is not ("simulate" or "scale" or "guidance"))
{
    Console.Error.WriteLine("usage: simulate|scale|guidance --out <dir> [--sha <rev>] | bench <BenchmarkDotNet args>");
    return 2;
}

Evidence.Run(mode, output, Option("--sha") ?? "unrecorded");
return 0;

string? Option(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
