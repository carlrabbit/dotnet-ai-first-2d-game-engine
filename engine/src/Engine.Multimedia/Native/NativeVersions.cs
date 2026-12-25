using System.Reflection;
using SDL3;

namespace Engine.Multimedia.Native;

/// <summary>Versions actually loaded in this process, not the versions that were requested.</summary>
public sealed record NativeVersions(
    string SdlNative,
    string SdlRevision,
    string MixerNative,
    string Binding)
{
    public static NativeVersions Query() => new(
        Format(SDL.GetVersion()),
        SDL.GetRevision(),
        Format(Mixer.Version()),
        typeof(SDL).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(SDL).Assembly.GetName().Version?.ToString() ?? "unknown");

    private static string Format(int version) =>
        $"{version / 1000000}.{version / 1000 % 1000}.{version % 1000}";
}
