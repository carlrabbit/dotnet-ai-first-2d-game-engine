using M069.Scratchpad;

var (mode, output) = (args.Length > 0 ? args[0] : "", Option("--out"));
if (mode == "bench")
{
    BenchmarkDotNet.Running.BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args[1..]);
    return 0;
}

if (mode == "sp2-control" && output is not null)
{
    M069.Scratchpad.Sp2.Control.Write(output);
    M069.Scratchpad.Sp2.Control.Write(output, session =>
    {
        var locomotion = new M069.Scratchpad.Sp2.Locomotion();
        foreach (var id in session.Ids)
        {
            locomotion.Assign(id, Array.IndexOf(session.Ids, id), M069.Scratchpad.Sp2.Policy.A);
        }

        session.World.Movement.Locomotion = locomotion;
    }, "seam-a");
    return 0;
}

if (mode == "sp2-study" && output is not null)
{
    new M069.Scratchpad.Sp2.Study(output, Option("--sha") ?? "unrecorded").Run();
    return 0;
}

if (mode == "sp2-lifetime" && output is not null)
{
    return M069.Scratchpad.Sp2.Lifetime.Run(output);
}

if (mode == "sp3-verify" && output is not null)
{
    return M069.Scratchpad.Sp3.Verify.Run(output);
}

if (mode is "sp3-study" or "sp3-tune" && output is not null)
{
    new M069.Scratchpad.Sp3.Study3(output, Option("--sha") ?? "unrecorded", mode == "sp3-tune").Run();
    return 0;
}

if (mode == "sp3-lifetime" && output is not null)
{
    return M069.Scratchpad.Sp3.Lifetime3.Run(output);
}

if (mode == "sp3-cost" && output is not null)
{
    M069.Scratchpad.Sp3.Perf3.Run(output, Option("--sha") ?? "unrecorded");
    return 0;
}

if (mode == "sp2-cost" && output is not null)
{
    M069.Scratchpad.Sp2.Perf.Run(output, Option("--sha") ?? "unrecorded");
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
