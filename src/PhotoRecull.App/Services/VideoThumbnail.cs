using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ImageMagick;

namespace PhotoRecull.App.Services;

// A video's picture from Windows' own thumbnail maker, called directly: a player set as the
// default one, such as VLC, can make the shell give its icon instead. Windows.Media.Editing
// could give a frame too, but takes hundreds of MB for each video.
internal static partial class VideoThumbnail
{
    private static readonly Guid WindowsThumbnailMaker = new("9DBD2C50-62AD-11D0-B806-00C04FD706EC");
    private static readonly Guid ShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    // It fails now and then when used for several videos at once, and is no slower one by one.
    private static readonly SemaphoreSlim OneAtATime = new(1);

    // Null when Windows can't play the video, for want of a codec.
    public static async Task<MagickImage?> LoadOrNullAsync(string path, int longestSidePixels)
    {
        await OneAtATime.WaitAsync();
        try
        {
            return Load(path, longestSidePixels);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    private static MagickImage Load(string path, int longestSidePixels)
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(WindowsThumbnailMaker, IntPtr.Zero, InProcessServer, typeof(IInitializeWithItem).GUID, out var maker));
        try
        {
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ShellItem, out var item));
            try
            {
                maker.Initialize(item, mode: 0);
            }
            finally
            {
                Marshal.Release(item);
            }
            ((IThumbnailProvider)maker).GetThumbnail((uint)longestSidePixels, out var bitmap, out _);
            try
            {
                return ToImage(bitmap);
            }
            finally
            {
                DeleteObject(bitmap);
            }
        }
        finally
        {
            // What it holds is far larger than .NET knows, so it isn't left to be collected.
            ((ComObject)(object)maker).FinalRelease();
        }
    }

    private static MagickImage ToImage(IntPtr bitmap)
    {
        if (GetObject(bitmap, Marshal.SizeOf<Bitmap>(), out var size) == 0)
            throw new InvalidOperationException("The thumbnail isn't a bitmap.");
        // A negative height asks for the top row first.
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32,
        };
        var pixels = new byte[size.Width * size.Height * 4];
        var screen = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(screen, bitmap, 0, (uint)size.Height, pixels, ref header, 0) == 0)
                throw new InvalidOperationException("The thumbnail's pixels can't be read.");
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, screen);
        }
        var image = new MagickImage();
        image.ReadPixels(pixels, new PixelReadSettings((uint)size.Width, (uint)size.Height, StorageType.Char, PixelMapping.BGRA));
        // Windows leaves the unused fourth byte 0, which would read as transparent.
        image.HasAlpha = false;
        return image;
    }

    // Not ComImport: its calls crash the app, where WinUI has its own handling of COM objects.
    [GeneratedComInterface, Guid("E357FCCD-A995-4576-B01F-234630154E96")]
    internal partial interface IThumbnailProvider
    {
        void GetThumbnail(uint longestSide, out IntPtr bitmap, out int alphaType);
    }

    [GeneratedComInterface, Guid("7F73BE3F-FB79-493C-A6C7-7EE14E245841")]
    internal partial interface IInitializeWithItem
    {
        void Initialize(IntPtr item, uint mode);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public short Planes;
        public short BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int HorizontalResolution;
        public int VerticalResolution;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    private const uint InProcessServer = 1;

    // UniqueComInterfaceMarshaller: an object of its own, which can be released on the spot.
    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(
        in Guid classId, IntPtr outer, uint context, in Guid interfaceId,
        [MarshalUsing(typeof(UniqueComInterfaceMarshaller<IInitializeWithItem>))] out IInitializeWithItem created);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid interfaceId, out IntPtr item);

    [LibraryImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static partial int GetObject(IntPtr handle, int size, out Bitmap bitmap);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(
        IntPtr deviceContext, IntPtr bitmap, uint firstRow, uint rows, [Out] byte[] pixels, ref BitmapInfoHeader header, uint colorUse);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr handle);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr window, IntPtr deviceContext);
}
