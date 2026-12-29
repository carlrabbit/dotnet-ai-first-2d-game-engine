using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Effects;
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
    TimeSpan? Completion)
{
    /// <summary>Effects added to the frame, including ones that draw nothing.</summary>
    public int Effects { get; init; }

    public int EffectQuads { get; init; }

    /// <summary>Effect instance data uploaded by this frame.</summary>
    public int EffectBytes { get; init; }
}

/// <summary>
/// GPU memory the renderer holds, by logical size. Instance and palette figures are retained
/// capacities; each buffer has an upload transfer buffer of the same size.
/// </summary>
public readonly record struct RendererResources(
    long AtlasTextureBytes,
    long EffectTextureBytes,
    long InstanceBufferBytes,
    long EffectBufferBytes,
    long PaletteBufferBytes);

public sealed record RendererOptions
{
    public int MaxAtlasPageSize { get; init; } = 2048;

    /// <summary>
    /// Returns bytecode for a stage and format ("dxil"/"spv"); null uses the built shaders. Stages
    /// are "vert"/"frag" for sprites and "effect.vert", "effect.frag", "composite.vert",
    /// "composite.frag" for transparency.
    /// </summary>
    public Func<string, string, byte[]>? ShaderSource { get; init; }

    /// <summary>Effect visuals to make resident. Without any, no transparency resource is created.</summary>
    public IReadOnlyList<EffectVisual> Effects { get; init; } = [];
}

/// <summary>
/// The single rendering path: all packages reside in one pair of texture arrays and the opaque
/// sprites of a frame are one instanced draw into a color + D32 float target, in tie-rank order
/// with a strict "nearer wins" depth test. Visible effects add one instanced blended draw and one
/// composite draw. Not thread safe; use on the thread that created the device.
/// </summary>
public sealed partial class SpriteRenderer : IDisposable
{
    private readonly GraphicsDevice _device;
    private IntPtr _pipeline;
    private IntPtr _sampler;
    private IntPtr _colorAtlas;
    private IntPtr _depthAtlas;
    private IntPtr _materialAtlas;
    private IntPtr _palettes;
    private IntPtr _paletteTransfer;
    private int _paletteCapacity;
    private PaletteSet? _uploadedPalettes;
    private int _uploadedVersion;
    private readonly FramePreparer _preparer;
    private readonly PaletteSet _identityPalette;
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
        Effects = EffectAtlas.Pack(options.Effects, options.MaxAtlasPageSize);
        _preparer = new FramePreparer(Atlas, Effects);
        _identityPalette = new PaletteSet(Atlas.Materials, 1);
        try
        {
            CreatePipeline(options.ShaderSource ?? EmbeddedShader);
            CreateSampler();
            _colorAtlas = CreateAtlasTexture(SDL.GPUTextureFormat.R8G8B8A8Unorm, Atlas.PageSize, Atlas.PageCount);
            _depthAtlas = CreateAtlasTexture(SDL.GPUTextureFormat.R8G8B8A8Unorm, Atlas.PageSize, Atlas.PageCount);

            // Without any material raster a 1x1 texture still satisfies the shader's binding.
            _materialAtlas = CreateAtlasTexture(SDL.GPUTextureFormat.R8G8Unorm, Math.Max(1, Atlas.RecolorPageSize), Math.Max(1, Atlas.RecolorPageCount));
            UploadAtlas(_colorAtlas, depth: false);
            UploadAtlas(_depthAtlas, depth: true);
            UploadMaterialAtlas();
            CreateTransparency(options.ShaderSource ?? EmbeddedShader);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public AtlasLayout Atlas { get; }

    public RenderTarget CreateTarget(int width, int height) => new(_device, width, height);

    /// <summary>A palette set over this renderer's materials, with only the identity palette.</summary>
    public PaletteSet CreatePalettes(int capacity = 16) => new(Atlas.Materials, capacity);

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
        bool waitForCompletion = false,
        PaletteSet? palettes = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(instances);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var started = Stopwatch.GetTimestamp();
        _preparer.Begin(camera, target.Width, target.Height, palettes);
        for (var i = 0; i < instances.Count; i++)
        {
            _preparer.Add(instances[i]);
        }

        _preparer.Complete();
        var prepare = Stopwatch.GetElapsedTime(started);
        return Submit(target, _preparer, clearColor, window, waitForCompletion, prepare);
    }

    /// <summary>
    /// Submits a frame the caller completed with its own <see cref="FramePreparer"/> over this
    /// atlas. The returned preparation time is zero: the caller measured its own.
    /// </summary>
    public FrameStats Render(
        RenderTarget target,
        FramePreparer frame,
        Vector4 clearColor = default,
        GameWindow? window = null,
        bool waitForCompletion = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!ReferenceEquals(frame.Atlas, Atlas))
        {
            throw new MultimediaException("atlas.not-resident", "the frame was prepared over another atlas");
        }

        if (frame.EffectCount > 0 && !ReferenceEquals(frame.Effects, Effects))
        {
            throw new MultimediaException("atlas.not-resident", "the frame's effects were prepared over another effect atlas");
        }

        if (frame.TargetWidth != target.Width || frame.TargetHeight != target.Height)
        {
            throw new MultimediaException("scene.frame.target", "the frame was prepared for another target size");
        }

        return Submit(target, frame, clearColor, window, waitForCompletion, TimeSpan.Zero);
    }

    private FrameStats Submit(
        RenderTarget target,
        FramePreparer frame,
        Vector4 clearColor,
        GameWindow? window,
        bool waitForCompletion,
        TimeSpan prepare)
    {
        var submitStarted = Stopwatch.GetTimestamp();
        ObjectDisposedException.ThrowIf(target.IsDisposed, target);
        var effects = frame.EffectQuads;
        var effectBytes = effects.Length * Unsafe.SizeOf<GpuEffect>();
        if (effects.Length > 0)
        {
            target.EnsureTransparency();
            EnsureEffectCapacity(effects.Length);
            Write(_effectTransfer, MemoryMarshal.AsBytes(effects), cycle: true);
        }

        var data = frame.Quads;
        EnsureCapacity(data.Length);
        var bytes = data.Length * Unsafe.SizeOf<GpuSprite>();
        if (data.Length > 0)
        {
            Write(_transfer, MemoryMarshal.AsBytes(data), cycle: true);
        }

        var palettes = frame.Palettes ?? _identityPalette;
        var refresh = !ReferenceEquals(palettes, _uploadedPalettes) || palettes.Version != _uploadedVersion;
        var paletteBytes = 0;
        if (refresh)
        {
            var entries = MemoryMarshal.AsBytes(palettes.Entries);
            paletteBytes = entries.Length;
            EnsurePaletteCapacity(paletteBytes);
            Write(_paletteTransfer, entries, cycle: true);
        }

        var command = SDL.AcquireGPUCommandBuffer(_device.Handle);
        if (command == IntPtr.Zero)
        {
            throw MultimediaException.Sdl("gpu.command", "SDL_AcquireGPUCommandBuffer");
        }

        if (data.Length > 0 || effects.Length > 0 || refresh)
        {
            var copy = SDL.BeginGPUCopyPass(command);
            if (data.Length > 0)
            {
                var source = new SDL.GPUTransferBufferLocation { TransferBuffer = _transfer };
                var destination = new SDL.GPUBufferRegion { Buffer = _instances, Size = (uint)bytes };
                SDL.UploadToGPUBuffer(copy, in source, in destination, true);
            }

            if (effects.Length > 0)
            {
                var source = new SDL.GPUTransferBufferLocation { TransferBuffer = _effectTransfer };
                var destination = new SDL.GPUBufferRegion { Buffer = _effectBuffer, Size = (uint)effectBytes };
                SDL.UploadToGPUBuffer(copy, in source, in destination, true);
            }

            if (refresh)
            {
                var source = new SDL.GPUTransferBufferLocation { TransferBuffer = _paletteTransfer };
                var destination = new SDL.GPUBufferRegion { Buffer = _palettes, Size = (uint)paletteBytes };
                SDL.UploadToGPUBuffer(copy, in source, in destination, true);
            }

            SDL.EndGPUCopyPass(copy);
        }

        // A frame without visible effects takes the opaque path unchanged, straight into the target.
        if (effects.Length == 0)
        {
            Draw(command, target, target.Color, data.Length, frame.Registration, clearColor, keepDepth: false);
        }
        else
        {
            Draw(command, target, target.Opaque, data.Length, frame.Registration, clearColor, keepDepth: true);
            DrawEffects(command, target, effects.Length);
            Composite(command, target);
        }

        // A failed presentation cancels the command buffer, so the upload only counts once submitted.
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

            MarkUploaded(palettes);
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

            MarkUploaded(palettes);
            submit = Stopwatch.GetElapsedTime(submitStarted);
        }

        var draws = (data.Length > 0 ? 1 : 0) + (effects.Length > 0 ? 2 : 0);
        return new FrameStats(frame.Instances, data.Length, draws, bytes, presented, prepare, submit, completion)
        {
            Effects = frame.EffectCount,
            EffectQuads = effects.Length,
            EffectBytes = effectBytes,
        };
    }

    private void MarkUploaded(PaletteSet palettes)
    {
        _uploadedPalettes = palettes;
        _uploadedVersion = palettes.Version;
    }

    private void EnsurePaletteCapacity(int bytes)
    {
        if (bytes <= _paletteCapacity && _palettes != IntPtr.Zero)
        {
            return;
        }

        var capacity = Math.Max(256, (int)BitOperations.RoundUpToPowerOf2((uint)bytes));
        _device.Release(ref _palettes, SDL.ReleaseGPUBuffer);
        _device.Release(ref _paletteTransfer, SDL.ReleaseGPUTransferBuffer);
        _paletteCapacity = 0;
        _uploadedPalettes = null;
        var info = new SDL.GPUBufferCreateInfo { Usage = SDL.GPUBufferUsageFlags.GraphicsStorageRead, Size = (uint)capacity };
        _palettes = _device.Track(SDL.CreateGPUBuffer(_device.Handle, in info), "create palette buffer");
        _paletteTransfer = CreateTransfer(SDL.GPUTransferBufferUsage.Upload, capacity);
        _paletteCapacity = capacity;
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

    private void Draw(
        IntPtr command, RenderTarget target, IntPtr into, int quads, Vector4 registration, Vector4 clear, bool keepDepth)
    {
        var color = new SDL.GPUColorTargetInfo
        {
            Texture = into,
            ClearColor = new SDL.FColor { R = clear.X, G = clear.Y, B = clear.Z, A = clear.W },
            LoadOp = SDL.GPULoadOp.Clear,
            StoreOp = SDL.GPUStoreOp.Store,
        };
        var depth = new SDL.GPUDepthStencilTargetInfo
        {
            Texture = target.Depth,
            ClearDepth = 0,
            LoadOp = SDL.GPULoadOp.Clear,
            StoreOp = keepDepth ? SDL.GPUStoreOp.Store : SDL.GPUStoreOp.DontCare,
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
                    new SDL.GPUTextureSamplerBinding { Texture = _materialAtlas, Sampler = _sampler },
                ],
                3);
            SDL.BindGPUFragmentStorageBuffers(pass, 0, [_palettes], 1);
            Vector4 viewport = new(target.Width, target.Height, 0, 0);
            var material = 1f / Math.Max(1, Atlas.RecolorPageSize);
            Vector4 atlas = new(1f / Atlas.PageSize, 1f / Atlas.PageSize, material, material);
            SDL.PushGPUVertexUniformData(command, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Vector4>(in viewport)), 16);
            var fragment = new SpriteFragmentFrame(atlas, registration, new Vector4(target.Width * 0.5f, target.Height * 0.5f, 0, 0));
            SDL.PushGPUFragmentUniformData(command, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<SpriteFragmentFrame>(in fragment)), 48);
            SDL.DrawGPUPrimitives(pass, 6, (uint)quads, 0, 0);
        }

        SDL.EndGPURenderPass(pass);
    }

    private readonly record struct SpriteFragmentFrame(Vector4 Atlas, Vector4 Registration, Vector4 HalfViewport);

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
        var name = stage.Contains('.', StringComparison.Ordinal) ? $"shaders/{stage}.{format}" : $"shaders/sprite.{stage}.{format}";
        using var stream = typeof(SpriteRenderer).Assembly.GetManifestResourceStream(name)
            ?? throw new MultimediaException("shader.missing", $"embedded shader '{name}' was not built");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private IntPtr CreateShader(byte[] code, string entryPoint, SDL.GPUShaderStage stage, uint samplers, uint storageBuffers, uint uniformBuffers = 1)
    {
        var info = new SDL.GPUShaderCreateInfo
        {
            Format = _device.ShaderFormat,
            Stage = stage,
            NumSamplers = samplers,
            NumStorageBuffers = storageBuffers,
            NumUniformBuffers = uniformBuffers,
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
            fragment = CreateShader(source("frag", format), "PSMain", SDL.GPUShaderStage.Fragment, samplers: 3, storageBuffers: 1);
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

    private IntPtr CreateAtlasTexture(SDL.GPUTextureFormat format, int size, int layers)
    {
        var info = new SDL.GPUTextureCreateInfo
        {
            Type = SDL.GPUTextureType.TextureType2DArray,
            Format = format,
            Usage = SDL.GPUTextureUsageFlags.Sampler,
            Width = (uint)size,
            Height = (uint)size,
            LayerCountOrDepth = (uint)layers,
            NumLevels = 1,
        };
        return _device.Track(SDL.CreateGPUTexture(_device.Handle, in info), "create atlas texture");
    }

    private void UploadAtlas(IntPtr texture, bool depth) =>
        UploadPages(texture, Atlas.PageSize, Atlas.PageCount, 4, (layer, page) =>
        {
            foreach (var package in Atlas.Packages)
            {
                var slots = Atlas.Resident(package).Slots;
                for (var index = 0; index < slots.Length; index++)
                {
                    var slot = slots[index];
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
            }
        });

    /// <summary>Package-local material ids become dense table indices, two bytes per texel.</summary>
    private void UploadMaterialAtlas() =>
        UploadPages(_materialAtlas, Atlas.RecolorPageSize, Atlas.RecolorPageCount, 2, (layer, page) =>
        {
            foreach (var package in Atlas.Packages)
            {
                var slots = Atlas.Resident(package).RecolorSlots;
                var dense = package.Materials.Select(m => Atlas.Materials.Resolve(m).Index).ToArray();
                for (var index = 0; index < slots.Length; index++)
                {
                    var slot = slots[index];
                    if (slot.Page != layer)
                    {
                        continue;
                    }

                    var sprite = package.Sprites[index];
                    var image = sprite.Recolor!;
                    for (var y = 0; y < image.Height; y++)
                    {
                        for (var x = 0; x < image.Width; x++)
                        {
                            var id = sprite.RecolorSample(x, y);
                            if (id != 0)
                            {
                                var at = (((slot.Y + y) * Atlas.RecolorPageSize) + slot.X + x) * 2;
                                page[at] = (byte)dense[id - 1];
                                page[at + 1] = (byte)(dense[id - 1] >> 8);
                            }
                        }
                    }
                }
            }
        });

    private void UploadPages(IntPtr texture, int size, int layers, int texelBytes, Action<int, byte[]> fill)
    {
        if (layers == 0)
        {
            return;
        }

        var pageBytes = checked(size * size * texelBytes);
        var page = new byte[pageBytes];
        var transfer = CreateTransfer(SDL.GPUTransferBufferUsage.Upload, pageBytes);
        try
        {
            for (var layer = 0; layer < layers; layer++)
            {
                Array.Clear(page);
                fill(layer, page);
                Write(transfer, page, cycle: true);
                var command = SDL.AcquireGPUCommandBuffer(_device.Handle);
                if (command == IntPtr.Zero)
                {
                    throw MultimediaException.Sdl("gpu.command", "SDL_AcquireGPUCommandBuffer");
                }

                var copy = SDL.BeginGPUCopyPass(command);
                var source = new SDL.GPUTextureTransferInfo { TransferBuffer = transfer, PixelsPerRow = (uint)size, RowsPerLayer = (uint)size };
                var destination = new SDL.GPUTextureRegion { Texture = texture, Layer = (uint)layer, W = (uint)size, H = (uint)size, D = 1 };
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
        _device.Release(ref _materialAtlas, SDL.ReleaseGPUTexture);
        _device.Release(ref _palettes, SDL.ReleaseGPUBuffer);
        _device.Release(ref _paletteTransfer, SDL.ReleaseGPUTransferBuffer);
        _device.Release(ref _instances, SDL.ReleaseGPUBuffer);
        _device.Release(ref _transfer, SDL.ReleaseGPUTransferBuffer);
        DisposeTransparency();
    }
}
