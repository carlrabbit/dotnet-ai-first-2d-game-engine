using SDL3;

namespace Engine.Multimedia.Native;

/// <summary>
/// Explicit ownership of SDL subsystems. Nothing in the library initializes SDL implicitly, so a
/// headless consumer of the pure types (packages, camera, actions) never touches native code.
/// The last disposed runtime calls SDL_Quit.
/// </summary>
public sealed class SdlRuntime : IDisposable
{
    private static readonly Lock Gate = new();
    private static int _live;
    private readonly SDL.InitFlags _flags;
    private bool _disposed;

    private SdlRuntime(SDL.InitFlags flags) => _flags = flags;

    public static int LiveCount => _live;

    public static SdlRuntime Initialize(bool video, bool audio)
    {
        var flags = SDL.InitFlags.Events;
        if (video)
        {
            flags |= SDL.InitFlags.Video;
        }

        if (audio)
        {
            flags |= SDL.InitFlags.Audio;
        }

        lock (Gate)
        {
            if (!SDL.InitSubSystem(flags))
            {
                var error = MultimediaException.Sdl("sdl.init", $"SDL_InitSubSystem({flags})");
                if (_live == 0)
                {
                    SDL.Quit();
                }

                throw error;
            }

            _live++;
        }

        return new SdlRuntime(flags);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (Gate)
        {
            SDL.QuitSubSystem(_flags);
            if (--_live == 0)
            {
                SDL.Quit();
            }
        }
    }
}
