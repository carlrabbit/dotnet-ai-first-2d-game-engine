using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SDL3;

namespace Engine.Multimedia.Rendering;

/// <summary>The blended pass of effects and its composition over the opaque result.</summary>
public sealed partial class SpriteRenderer
{
    private IntPtr _effectPipeline;
    private IntPtr _compositePipeline;
    private IntPtr _effectPages;
    private IntPtr _effectBuffer;
    private IntPtr _effectTransfer;
    private int _effectCapacity;

    /// <summary>The resident effect visuals; empty unless <see cref="RendererOptions.Effects"/> named some.</summary>
    public EffectAtlas Effects { get; }

    public RendererResources Resources => new(
        Atlas.TextureBytes,
        Effects.TextureBytes,
        (long)_capacity * Unsafe.SizeOf<GpuSprite>(),
        (long)_effectCapacity * Unsafe.SizeOf<GpuEffect>(),
        _paletteCapacity);

    private void CreateTransparency(Func<string, string, byte[]> source)
    {
        if (Effects.Visuals.Count == 0)
        {
            return;
        }

        const SDL.GPUTextureUsageFlags Usage = SDL.GPUTextureUsageFlags.ColorTarget | SDL.GPUTextureUsageFlags.Sampler;
        if (!SDL.GPUTextureSupportsFormat(_device.Handle, SDL.GPUTextureFormat.R16G16B16A16Float, SDL.GPUTextureType.TextureType2D, Usage))
        {
            throw new MultimediaException("gpu.format", "the device cannot blend into R16G16B16A16_FLOAT");
        }

        var premultipliedOver = new SDL.GPUColorTargetBlendState
        {
            EnableBlend = true,
            SrcColorBlendFactor = SDL.GPUBlendFactor.One,
            DstColorBlendFactor = SDL.GPUBlendFactor.OneMinusSrcAlpha,
            ColorBlendOp = SDL.GPUBlendOp.Add,
            SrcAlphaBlendFactor = SDL.GPUBlendFactor.One,
            DstAlphaBlendFactor = SDL.GPUBlendFactor.OneMinusSrcAlpha,
            AlphaBlendOp = SDL.GPUBlendOp.Add,
        };
        _effectPipeline = CreateEffectPipeline(
            source,
            "effect",
            (Samplers: 1, VertexStorage: 1, VertexUniforms: 1),
            new SDL.GPUColorTargetDescription { Format = SDL.GPUTextureFormat.R16G16B16A16Float, BlendState = premultipliedOver },
            depthTested: true);
        _compositePipeline = CreateEffectPipeline(
            source,
            "composite",
            (Samplers: 2, VertexStorage: 0, VertexUniforms: 0),
            new SDL.GPUColorTargetDescription { Format = SDL.GPUTextureFormat.R8G8B8A8Unorm },
            depthTested: false);
        if (Effects.PageCount > 0)
        {
            _effectPages = CreateAtlasTexture(SDL.GPUTextureFormat.R8G8B8A8Unorm, Effects.PageSize, Effects.PageCount);
            UploadEffectPages();
        }
    }

    private IntPtr CreateEffectPipeline(
        Func<string, string, byte[]> source,
        string program,
        (uint Samplers, uint VertexStorage, uint VertexUniforms) bindings,
        SDL.GPUColorTargetDescription color,
        bool depthTested)
    {
        var format = _device.ShaderFormat == SDL.GPUShaderFormat.DXIL ? "dxil" : "spv";
        var vertex = IntPtr.Zero;
        var fragment = IntPtr.Zero;
        try
        {
            vertex = CreateShader(source($"{program}.vert", format), "VSMain", SDL.GPUShaderStage.Vertex, 0, bindings.VertexStorage, bindings.VertexUniforms);
            fragment = CreateShader(source($"{program}.frag", format), "PSMain", SDL.GPUShaderStage.Fragment, bindings.Samplers, 0);
            var info = new SDL.GPUGraphicsPipelineCreateInfo
            {
                VertexShader = vertex,
                FragmentShader = fragment,
                PrimitiveType = SDL.GPUPrimitiveType.TriangleList,
                RasterizerState = new SDL.GPURasterizerState { FillMode = SDL.GPUFillMode.Fill, CullMode = SDL.GPUCullMode.None },
                MultisampleState = new SDL.GPUMultisampleState { SampleCount = SDL.GPUSampleCount.SampleCount1 },
                TargetInfo = new SDL.GPUGraphicsPipelineTargetInfo
                {
                    DepthStencilFormat = SDL.GPUTextureFormat.D32Float,
                    HasDepthStencilTarget = depthTested,
                },
            };
            if (depthTested)
            {
                // Tested against the opaque depth, strictly nearer, and never written.
                info.DepthStencilState = new SDL.GPUDepthStencilState
                {
                    CompareOp = SDL.GPUCompareOp.Greater,
                    EnableDepthTest = true,
                    EnableDepthWrite = false,
                };
            }

            SDL.GPUColorTargetDescription[] targets = [color];
            return _device.Track(SDL.CreateGPUGraphicsPipeline(_device.Handle, in info, [], [], targets), $"create {program} pipeline");
        }
        finally
        {
            _device.Release(ref vertex, SDL.ReleaseGPUShader);
            _device.Release(ref fragment, SDL.ReleaseGPUShader);
        }
    }

    private void UploadEffectPages() =>
        UploadPages(_effectPages, Effects.PageSize, Effects.PageCount, 4, (layer, page) =>
        {
            foreach (var visual in Effects.Visuals)
            {
                var slots = Effects.Slots(visual);
                for (var index = 0; index < slots.Length; index++)
                {
                    var slot = slots[index];
                    if (slot.Page != layer)
                    {
                        continue;
                    }

                    var image = visual.Image(index).Pixels!;
                    for (var row = 0; row < image.Height; row++)
                    {
                        Buffer.BlockCopy(
                            image.Pixels,
                            row * image.Width * 4,
                            page,
                            (((slot.Y + row) * Effects.PageSize) + slot.X) * 4,
                            image.Width * 4);
                    }
                }
            }
        });

    private void EnsureEffectCapacity(int quads)
    {
        if (quads <= _effectCapacity)
        {
            return;
        }

        var capacity = Math.Max(64, (int)BitOperations.RoundUpToPowerOf2((uint)quads));
        var bytes = checked(capacity * Unsafe.SizeOf<GpuEffect>());
        _device.Release(ref _effectBuffer, SDL.ReleaseGPUBuffer);
        _device.Release(ref _effectTransfer, SDL.ReleaseGPUTransferBuffer);
        _effectCapacity = 0;
        var info = new SDL.GPUBufferCreateInfo { Usage = SDL.GPUBufferUsageFlags.GraphicsStorageRead, Size = (uint)bytes };
        _effectBuffer = _device.Track(SDL.CreateGPUBuffer(_device.Handle, in info), "create effect buffer");
        _effectTransfer = CreateTransfer(SDL.GPUTransferBufferUsage.Upload, bytes);
        _effectCapacity = capacity;
    }

    private void DrawEffects(IntPtr command, RenderTarget target, int quads)
    {
        var color = new SDL.GPUColorTargetInfo
        {
            Texture = target.Layer,
            LoadOp = SDL.GPULoadOp.Clear,
            StoreOp = SDL.GPUStoreOp.Store,
        };
        var depth = new SDL.GPUDepthStencilTargetInfo
        {
            Texture = target.Depth,
            LoadOp = SDL.GPULoadOp.Load,
            StoreOp = SDL.GPUStoreOp.DontCare,
            StencilLoadOp = SDL.GPULoadOp.DontCare,
            StencilStoreOp = SDL.GPUStoreOp.DontCare,
        };
        var pass = SDL.BeginGPURenderPass(command, [color], 1, in depth);
        SDL.BindGPUGraphicsPipeline(pass, _effectPipeline);
        SDL.BindGPUVertexStorageBuffers(pass, 0, [_effectBuffer], 1);
        SDL.BindGPUFragmentSamplers(pass, 0, [new SDL.GPUTextureSamplerBinding { Texture = _effectPages, Sampler = _sampler }], 1);
        Vector4 viewport = new(target.Width, target.Height, 0, 0);
        Vector4 atlas = new(1f / Effects.PageSize, 1f / Effects.PageSize, 0, 0);
        SDL.PushGPUVertexUniformData(command, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Vector4>(in viewport)), 16);
        PushFragmentUniform(command, ref atlas);
        SDL.DrawGPUPrimitives(pass, 6, (uint)quads, 0, 0);
        SDL.EndGPURenderPass(pass);
    }

    private void Composite(IntPtr command, RenderTarget target)
    {
        var color = new SDL.GPUColorTargetInfo
        {
            Texture = target.Color,
            LoadOp = SDL.GPULoadOp.DontCare,
            StoreOp = SDL.GPUStoreOp.Store,
        };
        var pass = SDL.BeginGPURenderPass(command, [color], 1, IntPtr.Zero);
        SDL.BindGPUGraphicsPipeline(pass, _compositePipeline);
        SDL.BindGPUFragmentSamplers(
            pass,
            0,
            [
                new SDL.GPUTextureSamplerBinding { Texture = target.Opaque, Sampler = _sampler },
                new SDL.GPUTextureSamplerBinding { Texture = target.Layer, Sampler = _sampler },
            ],
            2);
        Vector4 size = new(1f / target.Width, 1f / target.Height, 0, 0);
        PushFragmentUniform(command, ref size);
        SDL.DrawGPUPrimitives(pass, 3, 1, 0, 0);
        SDL.EndGPURenderPass(pass);
    }

    private void DisposeTransparency()
    {
        _device.Release(ref _effectPipeline, SDL.ReleaseGPUGraphicsPipeline);
        _device.Release(ref _compositePipeline, SDL.ReleaseGPUGraphicsPipeline);
        _device.Release(ref _effectPages, SDL.ReleaseGPUTexture);
        _device.Release(ref _effectBuffer, SDL.ReleaseGPUBuffer);
        _device.Release(ref _effectTransfer, SDL.ReleaseGPUTransferBuffer);
    }
}
