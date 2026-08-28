using System.Runtime.InteropServices;
using DirectXTexNet;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Ordenador.Core.Gpu;

/// <summary>
/// Hardware BC7 encoder using DirectXTex's GPU compressor on a Direct3D 11 device.
/// BC7 is the expensive format, so it is the one worth offloading; BC1/BC3/BC5 stay on the CPU.
/// If no GPU / DirectX is available the encoder reports <see cref="Available"/> = false and callers
/// fall back to the CPU encoder — the tool never hard-depends on the GPU the way the old one did.
/// </summary>
public sealed class GpuBc7Encoder : IDisposable
{
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint numFeatureLevels, uint sdkVersion,
        out IntPtr device, out int featureLevel, out IntPtr context);

    private static readonly Lazy<GpuBc7Encoder?> _shared = new(TryCreate);
    /// <summary>Process-wide encoder, or null if no usable GPU was found.</summary>
    public static GpuBc7Encoder? Shared => _shared.Value;

    private readonly IntPtr _device;
    private readonly object _gate = new(); // D3D11 immediate-context use must be serialized
    public string AdapterInfo { get; }
    public bool Available => _device != IntPtr.Zero;

    private GpuBc7Encoder(IntPtr device, string info) { _device = device; AdapterInfo = info; }

    private static GpuBc7Encoder? TryCreate()
    {
        try
        {
            int hr = D3D11CreateDevice(IntPtr.Zero, 1 /*HARDWARE*/, IntPtr.Zero, 0,
                IntPtr.Zero, 0, 7 /*D3D11_SDK_VERSION*/, out IntPtr dev, out _, out _);
            if (hr != 0 || dev == IntPtr.Zero) return null;
            return new GpuBc7Encoder(dev, "Direct3D11 hardware device");
        }
        catch
        {
            return null; // d3d11.dll missing / headless — fall back to CPU
        }
    }

    /// <summary>
    /// Encode an RGBA image to BC7 (with a full mip chain) on the GPU and return per-mip raw block
    /// data, index 0 = largest — ready for a DDS or KTX2 writer. <paramref name="srgb"/> selects
    /// BC7_UNORM_SRGB. Thread-safe (serialized on the device).
    /// </summary>
    public byte[][] EncodeMips(Image<Rgba32> image, bool srgb, bool generateMips)
    {
        ScratchImage? owner = null;
        var bc7 = Compress(image, srgb, generateMips, ref owner);
        try
        {
            int count = bc7.GetImageCount();
            var levels = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                var im = bc7.GetImage(i);
                var buf = new byte[im.SlicePitch];
                Marshal.Copy(im.Pixels, buf, 0, buf.Length);
                levels[i] = buf;
            }
            return levels;
        }
        finally { bc7.Dispose(); owner?.Dispose(); }
    }

    /// <summary>Encode to a complete BC7 .dds file (bytes), GPU accelerated.</summary>
    public byte[] EncodeDds(Image<Rgba32> image, bool srgb, bool generateMips)
    {
        ScratchImage? owner = null;
        var bc7 = Compress(image, srgb, generateMips, ref owner);
        try
        {
            using var ms = bc7.SaveToDDSMemory(DDS_FLAGS.NONE);
            var buf = new byte[ms.Length];
            ms.Read(buf, 0, buf.Length);
            return buf;
        }
        finally { bc7.Dispose(); owner?.Dispose(); }
    }

    private ScratchImage Compress(Image<Rgba32> image, bool srgb, bool generateMips, ref ScratchImage? owner)
    {
        var tex = TexHelper.Instance;
        var src = tex.Initialize2D(DXGI_FORMAT.R8G8B8A8_UNORM, image.Width, image.Height, 1, 1, CP_FLAGS.NONE);
        CopyPixels(image, src.GetImage(0));

        ScratchImage input = src;
        if (generateMips)
        {
            input = src.GenerateMipMaps(TEX_FILTER_FLAGS.FANT, 0);
            src.Dispose();
        }
        owner = input; // caller disposes the pre-compression image

        var format = srgb ? DXGI_FORMAT.BC7_UNORM_SRGB : DXGI_FORMAT.BC7_UNORM;
        lock (_gate)
            return input.Compress(_device, format, TEX_COMPRESS_FLAGS.DEFAULT, 1.0f);
    }

    private static unsafe void CopyPixels(Image<Rgba32> image, DirectXTexNet.Image dst)
    {
        int rowBytes = image.Width * 4;
        long pitch = dst.RowPitch;
        byte* basePtr = (byte*)dst.Pixels;
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                fixed (Rgba32* srcRow = row)
                    Buffer.MemoryCopy(srcRow, basePtr + y * pitch, rowBytes, rowBytes);
            }
        });
    }

    public void Dispose()
    {
        if (_device != IntPtr.Zero) Marshal.Release(_device);
    }
}
