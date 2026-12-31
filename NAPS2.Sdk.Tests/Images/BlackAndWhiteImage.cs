using System.Runtime.InteropServices;
using NAPS2.Images.Bitwise;

namespace NAPS2.Sdk.Tests.Images;

/// <summary>
/// An image that has 1 bit per pixel in memory. The image types of some platforms (e.g. Gtk) never do that, so this
/// allows testing it everywhere.
/// </summary>
internal class BlackAndWhiteImage : IMemoryImage
{
    private readonly byte[] _data;
    private readonly PixelInfo _pixelInfo;

    public BlackAndWhiteImage(IMemoryImage source, SubPixelType subPixelType)
    {
        ImageContext = source.ImageContext;
        Width = source.Width;
        Height = source.Height;
        _pixelInfo = new PixelInfo(Width, Height, subPixelType);
        _data = new byte[_pixelInfo.Length];
        new CopyBitwiseImageOp().Perform(source, _data, _pixelInfo);
    }

    public ImageContext ImageContext { get; }
    public int Width { get; }
    public int Height { get; }
    public float HorizontalResolution => 0;
    public float VerticalResolution => 0;
    public ImagePixelFormat PixelFormat => ImagePixelFormat.BW1;
    public ImageFileFormat OriginalFileFormat { get; set; }
    public ImagePixelFormat LogicalPixelFormat { get; set; } = ImagePixelFormat.BW1;

    public ImageLockState Lock(LockMode lockMode, out BitwiseImageData imageData)
    {
        var handle = GCHandle.Alloc(_data, GCHandleType.Pinned);
        imageData = new BitwiseImageData(handle.AddrOfPinnedObject(), _pixelInfo);
        return new LockState(handle);
    }

    public void SetResolution(float xDpi, float yDpi) => throw new NotSupportedException();

    public void Save(string path, ImageFileFormat imageFormat = ImageFileFormat.Unknown,
        ImageSaveOptions? options = null) => throw new NotSupportedException();

    public void Save(Stream stream, ImageFileFormat imageFormat, ImageSaveOptions? options = null) =>
        throw new NotSupportedException();

    public IMemoryImage Clone() => throw new NotSupportedException();

    public void Dispose()
    {
    }

    private class LockState(GCHandle handle) : ImageLockState
    {
        public override void Dispose() => handle.Free();
    }
}
