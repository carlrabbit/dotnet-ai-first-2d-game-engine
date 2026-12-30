using SDL3;

namespace Engine.Multimedia;

/// <summary>A diagnosable failure with a stable code.</summary>
public sealed class MultimediaException : Exception
{
    public MultimediaException(string code, string message)
        : base($"{code}: {message}") => Code = code;

    public MultimediaException(string code, string message, Exception inner)
        : base($"{code}: {message}", inner) => Code = code;

    public string Code { get; }

    internal static MultimediaException Sdl(string code, string operation) =>
        new(code, $"{operation} failed: {SDL.GetError()}");
}
