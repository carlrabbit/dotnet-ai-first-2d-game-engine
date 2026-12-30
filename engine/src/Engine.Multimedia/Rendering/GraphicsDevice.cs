using Engine.Multimedia.Native;
using SDL3;

namespace Engine.Multimedia.Rendering;

public sealed record GraphicsDiagnostics(
    string Backend,
    string DeviceName,
    string DriverName,
    string DriverVersion,
    string ShaderFormat);

/// <summary>
/// A real SDL_GPU device. Offscreen use needs no window but still needs a GPU and driver; there
/// is no software or structural fallback.
/// </summary>
public sealed class GraphicsDevice : IDisposable
{
    private readonly SdlRuntime _runtime;
    private int _liveResources;

    private GraphicsDevice(SdlRuntime runtime, IntPtr handle, SDL.GPUShaderFormat format)
    {
        _runtime = runtime;
        Handle = handle;
        ShaderFormat = format;
    }

    internal IntPtr Handle { get; private set; }

    internal SDL.GPUShaderFormat ShaderFormat { get; }

    /// <summary>GPU objects and window claims created through this device and not yet released.</summary>
    public int LiveResources => _liveResources;

    public GraphicsDiagnostics Diagnostics
    {
        get
        {
            ObjectDisposedException.ThrowIf(Handle == IntPtr.Zero, this);
            var properties = SDL.GetGPUDeviceProperties(Handle);
            string Read(string name) => SDL.GetStringProperty(properties, name, "unknown");
            return new GraphicsDiagnostics(
                SDL.GetGPUDeviceDriver(Handle) ?? "unknown",
                Read(SDL.Props.GPUDeviceNameString),
                Read(SDL.Props.GPUDeviceDriverNameString),
                Read(SDL.Props.GPUDeviceDriverVersionString),
                ShaderFormat.ToString());
        }
    }

    /// <param name="backend">"direct3d12", "vulkan", or null for SDL's choice.</param>
    public static GraphicsDevice Create(string? backend = null, bool debug = false)
    {
        var runtime = SdlRuntime.Initialize(video: true, audio: false);
        var handle = SDL.CreateGPUDevice(SDL.GPUShaderFormat.DXIL | SDL.GPUShaderFormat.SPIRV, debug, backend);
        if (handle == IntPtr.Zero)
        {
            var error = MultimediaException.Sdl("gpu.device", $"SDL_CreateGPUDevice({backend ?? "default"})");
            runtime.Dispose();
            throw error;
        }

        var supported = SDL.GetGPUShaderFormats(handle);
        var format = (supported & SDL.GPUShaderFormat.DXIL) != 0 ? SDL.GPUShaderFormat.DXIL : SDL.GPUShaderFormat.SPIRV;
        return new GraphicsDevice(runtime, handle, format);
    }

    internal IntPtr Track(IntPtr resource, string operation)
    {
        if (resource == IntPtr.Zero)
        {
            throw MultimediaException.Sdl("gpu.resource", operation);
        }

        _liveResources++;
        return resource;
    }

    internal void Release(ref IntPtr resource, Action<IntPtr, IntPtr> release)
    {
        if (resource != IntPtr.Zero && Handle != IntPtr.Zero)
        {
            release(Handle, resource);
            _liveResources--;
        }

        resource = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        SDL.WaitForGPUIdle(Handle);
        SDL.DestroyGPUDevice(Handle);
        Handle = IntPtr.Zero;
        _runtime.Dispose();
    }
}
