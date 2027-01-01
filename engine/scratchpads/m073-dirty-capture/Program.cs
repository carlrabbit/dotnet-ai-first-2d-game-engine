using BenchmarkDotNet.Running;
using M073.DirtyCapture;

//   verify                              shadow copy checks of tracking and capture
//   study --out file.jsonl [stage...]   the staged matrix by phase; stages given are appended
//   bench --filter '*' [BDN options]    BenchmarkDotNet suites
switch (args.Length == 0 ? "" : args[0])
{
    case "verify":
        return Verify.Run();
    case "study" when args.Length >= 3 && args[1] == "--out":
        return Study.Run(args[2], args[3..]);
    case "bench":
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args[1..]);
        return 0;
    default:
        Console.Error.WriteLine("verify | study --out <file> [stage...] | bench [BenchmarkDotNet options]");
        return 2;
}
