using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Multimedia.Assets;
using SDL3;

namespace Engine.Multimedia.Rendering;

public readonly record struct FrameStats(
    int Instances,
    int Quads,
    int DrawCalls,
    int InstanceBytes,
    bool Presented,
    TimeSpan Prepare,
    TimeSpan Submit,
    TimeSpan? Completion);

public sealed record RendererOptions
{
    public int MaxAtlasPageSize { get; init; } = 2048;

    /// <summary>Returns bytecode for a stage and format ("vert"/"frag", "dxil"/"spv"); null uses the built shaders.</summary>
    public Func<string, string, byte[]>? ShaderSource { get; init; }
}

/// <summary>
/// The single rendering path: all packages reside in one pair of texture arrays and every frame is
/// one instanced draw into a color + D32 float target, in tie-rank order with a strict "nearer
/// wins" depth test. Not thread safe; use on the thread that created the device.
/// </summary>
public sealed class SpriteRenderer : IDisposable
{
    private readonly GraphicsDevice _device;
    private IntPtr _pipeline;
    private IntPtr _sampler;
    private IntPtr _colorAtlas;
    private IntPtr _depthAtlas;
    private IntPtr _instances;
    private IntPtr _transfer;
    private int _capacity;
    private bool _disposed;

    public SpriteRenderer(GraphicsDevice device, IReadOnlyList<SpritePackage> packages, RendererOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(packages);
        options ??= new RendererOptions();
        _device = device;
        Atlas = AtlasLayout.Pack(packages, options.MaxAtlasPageSize);
        try
        {
            CreatePipeline(options.ShaderSource ?? EmbeddedShader);
            CreateSampler();
            _colorAtlas = CreateAtlasTexture();
            _depthAtlas = CreateAtlasTexture();
            UploadAtlas(_colorAtlas, depth: false);
            UploadAtlas(_depthAtlas, depth: true);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public AtlasLayout Atlas { get; }

    public RenderTarget CreateTarget(int width, int height) => new(_device, width, height);

    /// <summary>
    /// Renders one frame into <paramref name="target"/> and, when a window is given, presents that
    /// same target. <paramref name="waitForCompletion"/> measures submit-to-fence time, which is
    /// a completion measurement and not a GPU timestamp.
    /// </summary>
    public FrameStats Render(
        RenderTarget target,
        IReadOnlyList<SpriteInstance> instances,
        Camera camera,
        Vector4 clearColor = default,
        GameWindow? window = null,
        bool waitForCompletion = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var started = Stopwatch.GetTimestamp();
        var prepared = SpritePreparer.Prepare(instances, camera, Atlas, target.Width, target.Height, out _);
        var data = new GpuSprite[prepared.Count];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = prepared[i].Gpu;
        }

        var prepare = Stopwatch.GetElapsedTime(started);
        var submitStarted = Stopwatch.GetTimestamp();
        EnsureCapacity(data.Length);
        var bytes = data.Length * Unsafe.SizeOf<GpuSprite>();
        if (data.Length > 0)
        {
            Write(_transfer, MemoryMarshal.AsBytes(data.AsSpan()), cycle: true);
        }

        var command = SDL.AcquireGPUCommandBuffer(_device.Handle);
        if (command == IntPtr.Zero)
        {
            throw MultimediaException.Sdl("gpu.command", "SDL_AcquireGPUCommandBuffer");
        }

        if (data.Length > 0)
        {
            var copy = SDL.BeginGPUCopyPass(command);
            var source = new SDL.GPUTransferBufferLocation { TransferBuffer = _transfer };
            var destination = new SDL.GPUBufferRegion { Buffer = _instances, Size = (uint)bytes };
            SDL.UploadToGPUBuffer(copy, in source, in destination, true);
            SDL.EndGPUCopyPass(copy);
        }

        Draw(command, target, data.Length, clearColor);
        var presented = window is not null && Present(command, target, window);

        TimeSpan submit;
        TimeSpan? completion = null;
        if (waitForCompletion)
        {
            var fence = SDL.SubmitGPUCommandBufferAndAcquireFence(command);
            if (fence == IntPtr.Zero)
            {
                throw MultimediaException.Sdl("gpu.submit", "SDL_SubmitGPUCommandBufferAndAcquireFence");
            }

            submit = Stopwatch.GetElapsedTime(submitStarted);
            Wait(fence);
            completion = Stopwatch.GetElapsedTime(submitStarted);
        }
        else
        {
            if (!SDL.SubmitGPUCommandBuffer(command))
            {
                throw MultimediaException.Sdl("gpu.submit", "SDL_SubmitGPUCommandBuffer");
            }

            submit = Stopwatch.GetElapsedTime(submitStarted);
        }

        return new FrameStats(instances.Count, data.Length, data.Length > 0 ? 1 : 0, bytes, presented, prepare, submit, completion);
    }

    /// <summary>Reads the target's color attachment back from the GPU.</summary>
    public RgbaImage ReadPixels(RenderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var size = checked(target.Width * target.Height * 4);
        var download = CreateTransfer(SDL.GPUTransferBufferUsage.Download, size);
        try
        {
            var command = SDL.AcquireGPUCommandBuffer(_device.Handle);
            if (command == IntPtr.Zero)
            {
                throw MultimediaException.Sdl("gpu.command", "SDL_AcquireGPUCommandBuffer");
            }

            var copy = SDL.BeginGPUCopyPass(command);
            var region = new SDL.GPUTextureRegion { Texture = target.Color, W = (uint)target.Width, H = (uint)target.Height, D = 1 };
            var destination = new SDL.GPUTextureTransferInfo { TransferBuffer = download, PixelsPerRow = (uint)target.Width, RowsPerLayer = (uint)target.Height };
            SDL.DownloadFromGPUTexture(copy, in region, in destination);
            SDL.EndGPUCopyPass(copy);
            var fence = SDL.SubmitGPUCommandBufferAndAcquireFence(command);
            if (fence == IntPtr.Zero)
            {
                throw MultimediaException.Sdl("gpu.submit", "SDL_SubmitGPUCommandBufferAndAcquireFence");
            }

            Wait(fence);
            var pixels = new byte[size];
            var mapped = SDL.MapGPUTransferBuffer(_device.Handle, download, false);
            if (mapped == IntPtr.Zero)
            {
                throw MultimediaException.Sdl("gpu.map", "SDL_MapGPUTransferBuffer");
            }

            Marshal.Copy(mapped, pixels, 0, size);
            SDL.UnmapGPUTransferBuffer(_device.Handle, download);
            return new RgbaImage(target.Width, target.Height, pixels);
        }
        finally
        {
            _device.Release(ref download, SDL.ReleaseGPUTransferBuffer);
        }
    }

    private void Draw(IntPtr command, RenderTarget target, int quads, Vector4 clear)
    {
        var color = new SDL.GPUColorTargetInfo
        {
            Texture = target.Color,
            ClearColor = new SDL.FColor { R = clear.X, G = clear.Y, B = clear.Z, A = clear.W },
            LoadOp = SDL.GPULoadOp.Clear,
            StoreOp = SDL.GPUStoreOp.Store,
        };
        var depth = new SDL.GPUDepthStencilTargetInfo
        {
            Texture = target.Depth,
            ClearDepth = 0,
            LoadOp = SDL.GPULoadOp.Clear,
            StoreOp = SDL.GPUStoreOp.DontCare,
            StencilLoadOp = SDL.GPULoadOp.DontCare,
            StencilStoreOp = SDL.GPUStoreOp.DontCare,
        };
        var pass = SDL.BeginGPURenderPass(command, [color], 1, in depth);
        if (quads > 0)
        {
            SDL.BindGPUGraphicsPipeline(pass, _pipeline);
            SDL.BindGPUVertexStorageBuffers(pass, 0, [_instances], 1);
            SDL.BindGPUFragmentSamplers(
                pass,
                0,
                [
                    new SDL.GPUTextureSamplerBinding { Texture = _colorAtlas, Sampler = _sampler },
                    new SDL.GPUTextureSamplerBinding { Texture = _depthAtlas, Sampler = _sampler },
                ],
                2);
            Vector4 viewport = new(target.Width, target.Height, 0, 0);
            Vector4 atlas = new(1f / Atlas.PageSize, 1f / Atlas.PageSize, 0, 0);
            SDL.PushGPUVertexUniformData(command, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Vector4>(in viewport)), 16);
            PushFragmentUniform(command, ref atlas);
            SDL.DrawGPUPrimitives(pass, 6, (uint)quads, 0, 0);
        }

        SDL.EndGPURenderPass(pass);
    }

    private static unsafe void PushFragmentUniform(IntPtr command, ref Vector4 value)
    {
        fixed (Vector4* pointer = &value)
        {
            SDL.PushGPUFragmentUniformData(command, 0, (IntPtr)pointer, 16);
        }
    }

    private static bool Present(IntPtr command, RenderTarget target, GameWindow window)
    {
        if (!SDL.WaitAndAcquireGPUSwapchainTexture(command, window.Handle, out var swapchain, out var width, out var height))
        {
            // Nothing was acquired, so the command buffer can still be discarded.
            SDL.CancelGPUCommandBuffer(command);
            throw MultimediaException.Sdl("window.swapchain", "SDL_WaitAndAcquireGPUSwapchainTexture");
        }

        // A minimized window has no swapchain image; the offscreen result is still produced.
        if (swapchain == IntPtr.Zero)
        {
            return false;
        }

        var blit = new SDL.GPUBlitInfo
        {
            Source = new SDL.GPUBlitRegion { Texture = target.Color, W = (uint)target.Width, H = (uint)target.Height },
            Destination = new SDL.GPUBlitRegion { Texture = swapchain, W = width, H = height },
            LoadOp = SDL.GPULoadOp.DontCare,
            Filter = SDL.GPUFilter.Nearest,
        };
        SDL.BlitGPUTexture(command, in blit);
        return true;
    }

    private void Wait(IntPtr fence)
    {
        try
        {
            if (!SDL.WaitForGPUFences(_device.Handle, true, [fence], 1))
            {
                throw MultimediaException.Sdl("gpu.fence", "SDL_WaitForGPUFences");
            }
        }
        finally
        {
            SDL.ReleaseGPUFence(_device.Handle, fence);
        }
    }

    private static byte[] EmbeddedShader(string stage, string format)
    {
        var name = $"shaders/sprite.{stage}.{format}";
        using var stream = typeof(SpriteRenderer).Assembly.GetManifestResourceStream(name)
            ?? throw new MultimediaException("shader.missing", $"embedded shader '{name}' was not built");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private IntPtr CreateShader(byte[] code, string entryPoint, SDL.GPUShaderStage stage, uint samplers, uint storageBuffers)
    {
        var info = new SDL.GPUShaderCreateInfo
        {
            Format = _device.ShaderFormat,
            Stage = stage,
            NumSamplers = samplers,
            NumStorageBuffers = storageBuffers,
            NumUniformBuffers = 1,
        };
        return _device.Track(SDL.CreateGPUShader(_device.Handle, in info, code, entryPoint), $"create {stage} shader");
    }

    private void CreatePipeline(Func<string, string, byte[]> source)
    {
        var format = _device.ShaderFormat == SDL.GPUShaderFormat.DXIL ? "dxil" : "spv";
        var vertex = IntPtr.Zero;
        var fragment = IntPtr.Zero;
        try
        {
            vertex = CreateShader(source("vert", format), "VSMain", SDL.GPUShaderStage.Vertex, samplers: 0, storageBuffers: 1);
            fragment = CreateShader(source("frag", format), "PSMain", SDL.GPUShaderStage.Fragment, samplers: 2, storageBuffers: 0);
            var info = new SDL.GPUGraphicsPipelineCreateInfo
            {
                VertexShader = vertex,
                FragmentShader = fragment,
                PrimitiveType = SDL.GPUPrimitiveType.TriangleList,
                RasterizerState = new SDL.GPURasterizerState { FillMode = SDL.GPUFillMode.Fill, CullMode = SDL.GPUCullMode.None },
                MultisampleState = new SDL.GPUMultisampleState { SampleCount = SDL.GPUSampleCount.SampleCount1 },
                DepthStencilState = new SDL.GPUDepthStencilState
                {
                    CompareOp = SDL.GPUCompareOp.Greater,
                    EnableDepthTest = true,
                    EnableDepthWrite = true,
                },
                TargetInfo = new SDL.GPUGraphicsPipelineTargetInfo
                {
                    DepthStencilFormat = SDL.GPUTextureFormat.D32Float,
                    HasDepthStencilTarget = true,
                },
            };
            SDL.GPUColorTargetDescription[] targets = [new() { Format = SDL.GPUTextureFormat.R8G8B8A8Unorm }];
            _pipeline = _device.Track(SDL.CreateGPUGraphicsPipeline(_device.Handle, in info, [], [], targets), "create pipeline");
        }
        finally
        {
            _device.Release(ref vertex, SDL.ReleaseGPUShader);
            _device.Release(ref fragment, SDL.ReleaseGPUShader);
        }
    }

    private void CreateSampler()
    {
        var info = new SDL.GPUSamplerCreateInfo
        {
            MinFilter = SDL.GPUFilter.Nearest,
            MagFilter = SDL.GPUFilter.Nearest,
            MipmapMode = SDL.GPUSamplerMipmapMode.Nearest,
            AddressModeU = SDL.GPUSamplerAddressMode.ClampToEdge,
            AddressModeV = SDL.GPUSamplerAddressMode.ClampToEdge,
            AddressModeW = SDL.GPUSamplerAddressMode.ClampToEdge,
        };
        _sampler = _device.Track(SDL.CreateGPUSampler(_device.Handle, in info), "create sampler");
    }

    private IntPtr CreateAtlasTexture()
    {
        var info = new SDL.GPUTextureCreateInfo
        {
            Type = SDL.GPUTextureType.TextureType2DArray,
            Format = SDL.GPUTextureFormat.R8G8B8A8Unorm,
            Usage = SDL.GPUTextureUsageFlags.Sampler,
            Width = (uint)Atlas.PageSize,
            Height = (uint)Atlas.PageSize,
            LayerCountOrDepth = (uint)Atlas.PageCount,
            NumLevels = 1,
        };
        return _device.Track(SDL.CreateGPUTexture(_device.Handle, in info), "create atlas texture");
    }

    private void UploadAtlas(IntPtr texture, bool depth)
    {
        var pageBytes = checked(Atlas.PageSize * Atlas.PageSize * 4);
        var page = new byte[pageBytes];
        var transfer = CreateTransfer(SDL.GPUTransferBufferUsage.Upload, pageBytes);
        try
        {
            for (var layer = 0; layer < Atlas.PageCount; layer++)
            {
                Array.Clear(page);
                foreach (var ((package, index), slot) in Atlas.Entries)
                {
                    if (slot.Page != layer)
                    {
                        continue;
                    }

                    var sprite = package.Sprites[index];
                    var image = (depth ? sprite.Depth : sprite.Color)!;
                    for (var row = 0; row < image.Height; row++)
                    {
                        Buffer.BlockCopy(
                            image.Pixels,
                            row * image.Width * 4,
                            page,
                            (((slot.Y + row) * Atlas.PageSize) + slot.X) * 4,
                            image.Width * 4);
                    }
                }

                Write(transfer, page, cycle: true);
                var command = SDL.AcquireGPUCommandBuffer(_device.Handle);
                if (command == IntPtr.Zero)
                {
                    throw MultimediaException.Sdl("gpu.command", "SDL_AcquireGPUCommandBuffer");
                }

                var copy = SDL.BeginGPUCopyPass(command);
                var source = new SDL.GPUTextureTransferInfo { TransferBuffer = transfer, PixelsPerRow = (uint)Atlas.PageSize, RowsPerLayer = (uint)Atlas.PageSize };
                var destination = new SDL.GPUTextureRegion { Texture = texture, Layer = (uint)layer, W = (uint)Atlas.PageSize, H = (uint)Atlas.PageSize, D = 1 };
                SDL.UploadToGPUTexture(copy, in source, in destination, false);
                SDL.EndGPUCopyPass(copy);
                if (!SDL.SubmitGPUCommandBuffer(command))
                {
                    throw MultimediaException.Sdl("gpu.submit", "SDL_SubmitGPUCommandBuffer");
                }
            }
        }
        finally
        {
            _device.Release(ref transfer, SDL.ReleaseGPUTransferBuffer);
        }
    }

    private IntPtr CreateTransfer(SDL.GPUTransferBufferUsage usage, int size)
    {
        var info = new SDL.GPUTransferBufferCreateInfo { Usage = usage, Size = (uint)size };
        return _device.Track(SDL.CreateGPUTransferBuffer(_device.Handle, in info), "create transfer buffer");
    }

    private unsafe void Write(IntPtr transfer, ReadOnlySpan<byte> data, bool cycle)
    {
        var mapped = SDL.MapGPUTransferBuffer(_device.Handle, transfer, cycle);
        if (mapped == IntPtr.Zero)
        {
            throw MultimediaException.Sdl("gpu.map", "SDL_MapGPUTransferBuffer");
        }

        data.CopyTo(new Span<byte>((void*)mapped, data.Length));
        SDL.UnmapGPUTransferBuffer(_device.Handle, transfer);
    }

    private void EnsureCapacity(int quads)
    {
        if (quads <= _capacity && _instances != IntPtr.Zero)
        {
            return;
        }

        var capacity = Math.Max(64, (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, quads)));
        var bytes = capacity * Unsafe.SizeOf<GpuSprite>();
        _device.Release(ref _instances, SDL.ReleaseGPUBuffer);
        _device.Release(ref _transfer, SDL.ReleaseGPUTransferBuffer);
        _capacity = 0;
        var info = new SDL.GPUBufferCreateInfo { Usage = SDL.GPUBufferUsageFlags.GraphicsStorageRead, Size = (uint)bytes };
        _instances = _device.Track(SDL.CreateGPUBuffer(_device.Handle, in info), "create instance buffer");
        _transfer = CreateTransfer(SDL.GPUTransferBufferUsage.Upload, bytes);
        _capacity = capacity;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _device.Release(ref _pipeline, SDL.ReleaseGPUGraphicsPipeline);
        _device.Release(ref _sampler, SDL.ReleaseGPUSampler);
        _device.Release(ref _colorAtlas, SDL.ReleaseGPUTexture);
        _device.Release(ref _depthAtlas, SDL.ReleaseGPUTexture);
        _device.Release(ref _instances, SDL.ReleaseGPUBuffer);
        _device.Release(ref _transfer, SDL.ReleaseGPUTransferBuffer);
    }
}
