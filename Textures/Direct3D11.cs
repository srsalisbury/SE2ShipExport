using System.Runtime.InteropServices;

namespace SE2ShipExport;

/// <summary>
/// The few Direct3D 11 calls <see cref="GpuDecoder"/> needs, without a wrapper library. A COM object is a pointer to a
/// table of its methods; the numbers below are their places in that table, fixed forever by the D3D11 ABI (the order
/// of the declarations in d3d11.h). Methods that create something return a new reference: free it with
/// <see cref="Release"/>. Failures throw.
/// </summary>
internal static unsafe class Direct3D11
{
    /// <summary>The largest texture side of feature level 11_0.</summary>
    public const int MaxTextureSize = 16384;

    public const uint FormatBc7 = 98;              // DXGI_FORMAT_BC7_UNORM: bytes as stored, no sRGB conversion
    public const uint FormatRawBuffer = 39;        // DXGI_FORMAT_R32_TYPELESS
    public const uint UsageDefault = 0, UsageImmutable = 1, UsageStaging = 3;
    public const uint BindShaderResource = 0x8, BindUnorderedAccess = 0x80;
    public const uint CpuAccessRead = 0x20000;
    public const uint MiscAllowRawViews = 0x20;
    public const uint ViewOfBuffer = 1;            // D3D11_UAV_DIMENSION_BUFFER
    public const uint RawBufferView = 1;           // D3D11_BUFFER_UAV_FLAG_RAW

    private const int DriverTypeHardware = 1;
    private const uint FeatureLevel11 = 0xB000, SdkVersion = 7, MapRead = 1;

    /// <summary>A graphics device of our own, with its command context.</summary>
    public static void CreateDevice(out void* device, out void* context)
    {
        uint level = FeatureLevel11;   // compute shaders and BC7
        void* newDevice, newContext;
        Check(D3D11CreateDevice(null, DriverTypeHardware, 0, 0, &level, 1, SdkVersion, &newDevice, null, &newContext));
        device = newDevice;
        context = newContext;
    }

    /// <summary>How the device shares the card with others: -7 (last) to 7. Ignored where it isn't supported.</summary>
    public static void SetGpuPriority(void* device, int priority)
    {
        const int SetGpuThreadPriority = 10;   // IDXGIDevice
        Guid dxgiDeviceId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        void* dxgiDevice;
        int result = ((delegate* unmanaged<void*, Guid*, void**, int>)Method(device, QueryInterface))(device, &dxgiDeviceId, &dxgiDevice);
        if (result < 0)
            return;
        ((delegate* unmanaged<void*, int, int>)Method(dxgiDevice, SetGpuThreadPriority))(dxgiDevice, priority);
        Release(ref dxgiDevice);
    }

    // IUnknown
    private const int QueryInterface = 0, ReleaseReference = 2;

    public static void Release(ref void* comObject)
    {
        if (comObject != null)
            ((delegate* unmanaged<void*, uint>)Method(comObject, ReleaseReference))(comObject);
        comObject = null;
    }

    // ID3D11Device
    private const int CreateBufferSlot = 3, CreateTexture2DSlot = 5, CreateShaderResourceViewSlot = 7,
        CreateUnorderedAccessViewSlot = 8, CreateComputeShaderSlot = 18;

    public static void* CreateBuffer(void* device, BufferDescription description)
    {
        void* buffer;
        Check(((delegate* unmanaged<void*, BufferDescription*, void*, void**, int>)Method(device, CreateBufferSlot))(
            device, &description, null, &buffer));
        return buffer;
    }

    public static void* CreateTexture(void* device, TextureDescription description, SubresourceData pixels)
    {
        void* texture;
        Check(((delegate* unmanaged<void*, TextureDescription*, SubresourceData*, void**, int>)Method(device, CreateTexture2DSlot))(
            device, &description, &pixels, &texture));
        return texture;
    }

    /// <summary>Lets a shader read the whole <paramref name="texture"/>.</summary>
    public static void* CreateShaderResourceView(void* device, void* texture)
    {
        void* view;
        Check(((delegate* unmanaged<void*, void*, void*, void**, int>)Method(device, CreateShaderResourceViewSlot))(
            device, texture, null, &view));
        return view;
    }

    /// <summary>Lets a shader write to <paramref name="buffer"/>.</summary>
    public static void* CreateUnorderedAccessView(void* device, void* buffer, BufferViewDescription description)
    {
        void* view;
        Check(((delegate* unmanaged<void*, void*, BufferViewDescription*, void**, int>)Method(device, CreateUnorderedAccessViewSlot))(
            device, buffer, &description, &view));
        return view;
    }

    /// <summary>Compiles HLSL with an entry point "main".</summary>
    public static void* CreateComputeShader(void* device, ReadOnlySpan<byte> hlsl)
    {
        const int GetBufferPointer = 3, GetBufferSize = 4;   // ID3DBlob
        void* code, shader;
        fixed (byte* source = hlsl, entryPoint = "main\0"u8, target = "cs_5_0\0"u8)
            Check(D3DCompile(source, (nuint)hlsl.Length, null, null, null, entryPoint, target, 0, 0, &code, null));
        void* bytes = ((delegate* unmanaged<void*, void*>)Method(code, GetBufferPointer))(code);
        nuint size = ((delegate* unmanaged<void*, nuint>)Method(code, GetBufferSize))(code);
        int result = ((delegate* unmanaged<void*, void*, nuint, void*, void**, int>)Method(device, CreateComputeShaderSlot))(
            device, bytes, size, null, &shader);
        Release(ref code);
        Check(result);
        return shader;
    }

    // ID3D11DeviceContext
    private const int MapSlot = 14, UnmapSlot = 15, DispatchSlot = 41, CopySubresourceRegionSlot = 46,
        CsSetShaderResourcesSlot = 67, CsSetUnorderedAccessViewsSlot = 68, CsSetShaderSlot = 69;

    /// <summary>Runs a compute shader with one input (t0) and one output (u0).</summary>
    public static void RunComputeShader(void* context, void* shader, void* input, void* output, uint groupsX, uint groupsY)
    {
        ((delegate* unmanaged<void*, uint, uint, void**, void>)Method(context, CsSetShaderResourcesSlot))(context, 0, 1, &input);
        ((delegate* unmanaged<void*, uint, uint, void**, uint*, void>)Method(context, CsSetUnorderedAccessViewsSlot))(
            context, 0, 1, &output, null);
        ((delegate* unmanaged<void*, void*, void**, uint, void>)Method(context, CsSetShaderSlot))(context, shader, null, 0);
        ((delegate* unmanaged<void*, uint, uint, uint, void>)Method(context, DispatchSlot))(context, groupsX, groupsY, 1);
    }

    /// <summary>Copies the first <paramref name="byteCount"/> bytes between two buffers.</summary>
    public static void CopyBuffer(void* context, void* from, void* to, int byteCount)
    {
        var range = new Box { Right = (uint)byteCount, Bottom = 1, Back = 1 };
        ((delegate* unmanaged<void*, void*, uint, uint, uint, uint, void*, uint, Box*, void>)Method(context, CopySubresourceRegionSlot))(
            context, to, 0, 0, 0, 0, from, 0, &range);
    }

    /// <summary>The start of a staging buffer's contents. Waits for the card to finish its work.</summary>
    public static byte[] ReadBuffer(void* context, void* stagingBuffer, int byteCount)
    {
        MappedSubresource mapped;
        Check(((delegate* unmanaged<void*, void*, uint, uint, uint, MappedSubresource*, int>)Method(context, MapSlot))(
            context, stagingBuffer, 0, MapRead, 0, &mapped));
        byte[] contents = new ReadOnlySpan<byte>(mapped.Data, byteCount).ToArray();
        ((delegate* unmanaged<void*, void*, uint, void>)Method(context, UnmapSlot))(context, stagingBuffer, 0);
        return contents;
    }

    private static void* Method(void* comObject, int slot) => (*(void***)comObject)[slot];

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result, -1);

    // D3D11_... structures: the order and size of the fields are part of the ABI.

    public struct TextureDescription
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, MiscFlags;
    }

    public struct BufferDescription
    {
        public uint ByteWidth, Usage, BindFlags, CpuAccess, MiscFlags, StructureStride;
    }

    public struct BufferViewDescription
    {
        public uint Format, Dimension, FirstElement, ElementCount, Flags;
    }

    public struct SubresourceData
    {
        public void* Data;
        public uint RowPitch, SlicePitch;
    }

    private struct MappedSubresource
    {
        public void* Data;
        public uint RowPitch, DepthPitch;
    }

    private struct Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(void* adapter, int driverType, nint software, uint flags, uint* featureLevels,
        uint featureLevelCount, uint sdkVersion, void** device, uint* chosenLevel, void** context);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    private static extern int D3DCompile(byte* source, nuint sourceSize, byte* sourceName, void* defines, void* include,
        byte* entryPoint, byte* target, uint flags, uint effectFlags, void** code, void** errors);
}
