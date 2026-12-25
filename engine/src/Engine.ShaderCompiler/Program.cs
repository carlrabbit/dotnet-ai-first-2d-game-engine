using System.Runtime.InteropServices;
using SDL3;

// Offline HLSL -> DXIL and SPIR-V compilation with SDL_shadercross. Runs at build time only;
// the runtime loads the produced bytecode and never links the compiler.
if (args.Length != 2)
{
    Console.Error.WriteLine("usage: Engine.ShaderCompiler <source.hlsl> <output-directory>");
    return 2;
}

var source = File.ReadAllText(args[0]);
var name = Path.GetFileNameWithoutExtension(args[0]);
Directory.CreateDirectory(args[1]);

if (!ShaderCross.Init())
{
    Console.Error.WriteLine($"shadercross init failed: {SDL.GetError()}");
    return 1;
}

try
{
    foreach (var (stage, entry, suffix) in new[]
             {
                 (ShaderCross.ShaderStage.Vertex, "VSMain", "vert"),
                 (ShaderCross.ShaderStage.Fragment, "PSMain", "frag"),
             })
    {
        foreach (var format in new[] { "dxil", "spv" })
        {
            var info = new ShaderCross.HLSLInfo
            {
                Source = Marshal.StringToCoTaskMemUTF8(source),
                Entrypoint = Marshal.StringToCoTaskMemUTF8(entry),
                ShaderStage = stage,
            };
            try
            {
                UIntPtr size;
                var code = format == "dxil"
                    ? ShaderCross.CompileDXILFromHLSL(in info, out size)
                    : ShaderCross.CompileSPIRVFromHLSL(ref info, out size);
                if (code == IntPtr.Zero)
                {
                    Console.Error.WriteLine($"{args[0]} : error SHADER001: {entry} ({format}): {SDL.GetError()}");
                    return 1;
                }

                var bytes = new byte[checked((int)size)];
                Marshal.Copy(code, bytes, 0, bytes.Length);
                SDL.Free(code);
                File.WriteAllBytes(Path.Combine(args[1], $"{name}.{suffix}.{format}"), bytes);
            }
            finally
            {
                Marshal.FreeCoTaskMem(info.Source);
                Marshal.FreeCoTaskMem(info.Entrypoint);
            }
        }
    }
}
finally
{
    ShaderCross.Quit();
}

return 0;
