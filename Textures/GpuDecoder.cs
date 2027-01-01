using static SE2ShipExport.Direct3D11;

namespace SE2ShipExport;

/// <summary>
/// Decodes BC7 textures (nearly all of the game's) on the graphics card, whose texture units do it in hardware: the
/// same bytes as the CPU decoder (the format is defined exactly), many times faster. It has its own Direct3D 11 device,
/// independent of the game's renderer and at the lowest GPU priority, and works on any vendor's card. On any failure (no suitable
/// card, no video memory, a driver reset) it switches itself off for good and the caller decodes on the CPU.
/// Any thread; one image at a time.
/// </summary>
public sealed unsafe class GpuDecoder : IDisposable
{
    private const int LowestPriority = -7;

    /// <summary>Pixels per side that one shader group handles: numthreads in <see cref="Shader"/>.</summary>
    private const int GroupSize = 8;

    /// <summary>Reading a texel decodes it; the shader only writes the result out as packed RGBA8.</summary>
    private static ReadOnlySpan<byte> Shader => """
        Texture2D<float4> Source;
        RWByteAddressBuffer Pixels;
        [numthreads(8, 8, 1)]
        void main(uint3 position : SV_DispatchThreadID)
        {
            uint width, height;
            Source.GetDimensions(width, height);
            if (position.x >= width || position.y >= height) return;
            uint4 color = (uint4)round(Source.Load(uint3(position.xy, 0)) * 255);
            Pixels.Store((position.y * width + position.x) * 4, color.r | color.g << 8 | color.b << 16 | color.a << 24);
        }
        """u8;

    private readonly object _lock = new();
    private readonly Action<string>? _log;
    private void* _device, _context, _shader;
    private bool _off;

    // Kept between images and grown when needed: the shader writes to the first, the CPU reads the second.
    private void* _output, _outputView, _readback;
    private int _bufferSize;

    /// <param name="log">Told once if the card can't be used.</param>
    public GpuDecoder(Action<string>? log = null)
    {
        _log = log;
        try
        {
            CreateDevice(out _device, out _context);
            SetGpuPriority(_device, LowestPriority);
            _shader = CreateComputeShader(_device, Shader);
        }
        catch (Exception ex)
        {
            TurnOff(ex);
        }
    }

    public bool On => !_off;

    /// <summary>The RGBA8 pixels of one mip level, or null when the card can't do it: use the CPU then.</summary>
    /// <param name="blocks">The level's BC7 data.</param>
    public byte[]? Decode(ReadOnlySpan<byte> blocks, int width, int height)
    {
        if (!IsPossibleSize(width) || !IsPossibleSize(height))
            return null;
        lock (_lock)
        {
            if (_off)
                return null;
            void* texture = null, textureView = null;
            try
            {
                int byteCount = width * height * RgbaImage.BytesPerPixel;
                EnsureBuffers(byteCount);
                texture = CreateBc7Texture(blocks, width, height);
                textureView = CreateShaderResourceView(_device, texture);
                RunComputeShader(_context, _shader, textureView, _outputView, GroupsFor(width), GroupsFor(height));
                CopyBuffer(_context, _output, _readback, byteCount);
                return ReadBuffer(_context, _readback, byteCount);
            }
            catch (Exception ex)   // any: no video memory, for one, is an OutOfMemoryException
            {
                TurnOff(ex);
                return null;
            }
            finally
            {
                Release(ref textureView);
                Release(ref texture);
            }
        }
    }

    /// <summary>Direct3D wants whole 4x4 blocks at the top level. The few textures without them are tiny.</summary>
    private static bool IsPossibleSize(int side) => side % 4 == 0 && side is > 0 and <= MaxTextureSize;

    private static uint GroupsFor(int side) => (uint)(side + GroupSize - 1) / GroupSize;

    private void* CreateBc7Texture(ReadOnlySpan<byte> blocks, int width, int height)
    {
        const int BytesPerBlock = 16;
        fixed (byte* data = blocks)
        {
            var description = new TextureDescription
            {
                Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, SampleCount = 1,
                Format = FormatBc7, Usage = UsageImmutable, BindFlags = BindShaderResource,
            };
            return CreateTexture(_device, description, new SubresourceData { Data = data, RowPitch = (uint)width / 4 * BytesPerBlock });
        }
    }

    private void EnsureBuffers(int byteCount)
    {
        if (byteCount <= _bufferSize)
            return;
        ReleaseBuffers();
        _output = CreateBuffer(_device, new BufferDescription
        {
            ByteWidth = (uint)byteCount, Usage = UsageDefault, BindFlags = BindUnorderedAccess, MiscFlags = MiscAllowRawViews,
        });
        _outputView = CreateUnorderedAccessView(_device, _output, new BufferViewDescription
        {
            Format = FormatRawBuffer, Dimension = ViewOfBuffer, ElementCount = (uint)byteCount / 4, Flags = RawBufferView,
        });
        _readback = CreateBuffer(_device, new BufferDescription
        {
            ByteWidth = (uint)byteCount, Usage = UsageStaging, CpuAccess = CpuAccessRead,
        });
        _bufferSize = byteCount;
    }

    private void TurnOff(Exception reason)
    {
        ReleaseAll();
        _log?.Invoke($"Textures: decoding on the CPU, the graphics card can't be used ({reason.Message})");
    }

    public void Dispose()
    {
        lock (_lock)
            ReleaseAll();
    }

    private void ReleaseAll()
    {
        _off = true;
        ReleaseBuffers();
        Release(ref _shader);
        Release(ref _context);
        Release(ref _device);
    }

    private void ReleaseBuffers()
    {
        _bufferSize = 0;
        Release(ref _outputView);
        Release(ref _output);
        Release(ref _readback);
    }
}
