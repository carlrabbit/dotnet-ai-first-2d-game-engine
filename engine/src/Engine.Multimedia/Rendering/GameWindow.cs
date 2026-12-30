using SDL3;

namespace Engine.Multimedia.Rendering;

/// <summary>A window claimed by the GPU device. Presentation blits the shared render target.</summary>
public sealed class GameWindow : IDisposable
{
    private readonly GraphicsDevice _device;
    private IntPtr _window;
    private bool _claimed;

    public GameWindow(GraphicsDevice device, string title, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
        _window = SDL.CreateWindow(title, width, height, 0);
        if (_window == IntPtr.Zero)
        {
            throw MultimediaException.Sdl("window.create", "SDL_CreateWindow");
        }

        if (!SDL.ClaimWindowForGPUDevice(device.Handle, _window))
        {
            var error = MultimediaException.Sdl("window.claim", "SDL_ClaimWindowForGPUDevice");
            Dispose();
            throw error;
        }

        _claimed = true;
    }

    public IntPtr Handle => _window;

    /// <summary>The Win32 HWND, or zero elsewhere.</summary>
    public IntPtr NativeHandle =>
        SDL.GetPointerProperty(SDL.GetWindowProperties(_window), SDL.Props.WindowWin32HWNDPointer, IntPtr.Zero);

    public bool HasKeyboardFocus => SDL.GetKeyboardFocus() == _window;

    /// <summary>Asks the OS for the foreground; needed by automated runs started from a background process.</summary>
    public void TakeFocus()
    {
        SDL.SetHint(SDL.Hints.ForceRaiseWindow, "1");
        SDL.RaiseWindow(_window);
    }

    public void StartTextInput() => SDL.StartTextInput(_window);

    public void StopTextInput() => SDL.StopTextInput(_window);

    public void Dispose()
    {
        if (_window == IntPtr.Zero)
        {
            return;
        }

        if (_claimed)
        {
            SDL.WaitForGPUIdle(_device.Handle);
            SDL.ReleaseWindowFromGPUDevice(_device.Handle, _window);
            _claimed = false;
        }

        SDL.DestroyWindow(_window);
        _window = IntPtr.Zero;
    }
}
