using SDL3;

namespace Engine.Multimedia.Rendering;

/// <summary>The color and depth attachments that both interactive and offscreen paths render into.</summary>
public sealed class RenderTarget : IDisposable
{
    private readonly GraphicsDevice _device;
    private IntPtr _color;
    private IntPtr _depth;
    private IntPtr _opaque;
    private IntPtr _layer;

    internal RenderTarget(GraphicsDevice device, int width, int height)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384)
        {
            throw new MultimediaException("render.target.size", $"invalid target size {width}x{height}");
        }

        _device = device;
        Width = width;
        Height = height;
        try
        {
            _color = CreateTexture(SDL.GPUTextureFormat.R8G8B8A8Unorm, SDL.GPUTextureUsageFlags.ColorTarget | SDL.GPUTextureUsageFlags.Sampler);
            _depth = CreateTexture(SDL.GPUTextureFormat.D32Float, SDL.GPUTextureUsageFlags.DepthStencilTarget);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    internal IntPtr Color => _color;

    internal IntPtr Depth => _depth;

    /// <summary>Where the opaque pass draws in a frame with effects; zero until one was rendered.</summary>
    internal IntPtr Opaque => _opaque;

    /// <summary>Premultiplied linear effect accumulation; zero until a frame with effects.</summary>
    internal IntPtr Layer => _layer;

    internal bool IsDisposed => _color == IntPtr.Zero;

    /// <summary>
    /// Bytes of the two extra attachments, allocated by the first frame with visible effects and
    /// kept for reuse until the target is disposed; zero before.
    /// </summary>
    public long TransparencyBytes => _layer == IntPtr.Zero ? 0 : (long)Width * Height * (4 + 8);

    internal void EnsureTransparency()
    {
        if (_layer != IntPtr.Zero)
        {
            return;
        }

        const SDL.GPUTextureUsageFlags Usage = SDL.GPUTextureUsageFlags.ColorTarget | SDL.GPUTextureUsageFlags.Sampler;
        try
        {
            _opaque = CreateTexture(SDL.GPUTextureFormat.R8G8B8A8Unorm, Usage);
            _layer = CreateTexture(SDL.GPUTextureFormat.R16G16B16A16Float, Usage);
        }
        catch
        {
            _device.Release(ref _opaque, SDL.ReleaseGPUTexture);
            throw;
        }
    }

    private IntPtr CreateTexture(SDL.GPUTextureFormat format, SDL.GPUTextureUsageFlags usage)
    {
        var info = new SDL.GPUTextureCreateInfo
        {
            Type = SDL.GPUTextureType.TextureType2D,
            Format = format,
            Usage = usage,
            Width = (uint)Width,
            Height = (uint)Height,
            LayerCountOrDepth = 1,
            NumLevels = 1,
        };
        return _device.Track(SDL.CreateGPUTexture(_device.Handle, in info), $"create {format} target");
    }

    public void Dispose()
    {
        _device.Release(ref _color, SDL.ReleaseGPUTexture);
        _device.Release(ref _depth, SDL.ReleaseGPUTexture);
        _device.Release(ref _opaque, SDL.ReleaseGPUTexture);
        _device.Release(ref _layer, SDL.ReleaseGPUTexture);
    }
}
