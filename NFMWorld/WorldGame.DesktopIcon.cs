extern alias SDL3New;
using System.Buffers.Binary;
using NFMWorldLibrary;
using StbImageSharp;
using SDL = SDL3New::SDL3.SDL;

namespace NFMWorld;

public partial class WorldGame
{
    partial void SetDesktopIcon()
    {
        try
        {
            using var resource = typeof(WorldGame).Assembly.GetManifestResourceStream("NFMWorld.ApplicationIcon.ico")
                                 ?? throw new InvalidDataException("Application icon is missing.");
            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            using var png = OpenIconPng(buffer.GetBuffer(), (int)buffer.Length);
            var image = ImageResult.FromStream(png, ColorComponents.RedGreenBlueAlpha);
            SetWindowIcon(image);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not set the application icon: {ex.Message}");
        }
    }

    private static MemoryStream OpenIconPng(byte[] data, int size)
    {
        ReadOnlySpan<byte> icon = data.AsSpan(0, size);
        ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

        if (size < 6 || BinaryPrimitives.ReadUInt32LittleEndian(icon) != 0x00010000)
            throw new InvalidDataException("Invalid ICO header.");

        var count = BinaryPrimitives.ReadUInt16LittleEndian(icon[4..]);

        for (var i = 0; i < count && 6 + (i + 1) * 16 <= size; i++)
        {
            var entry = icon.Slice(6 + i * 16, 16);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);

            if (offset <= size
                && length <= size - offset
                && icon.Slice((int)offset, (int)length).StartsWith(pngSignature))

                return new MemoryStream(data, (int)offset, (int)length, writable: false);
        }

        throw new InvalidDataException("Application icon has no PNG image.");
    }

    private unsafe void SetWindowIcon(ImageResult image)
    {
        fixed (byte* pixels = image.Data)
        {
            var surface = (nint)SDL.SDL_CreateSurfaceFrom(
                image.Width,
                image.Height,
                SDL.SDL_PixelFormat.SDL_PIXELFORMAT_RGBA32,
                (nint)pixels,
                image.Width * 4
            );

            if (surface == 0)

                return;

            try
            {
                SDL.SDL_SetWindowIcon(Window.Handle, surface);
            }
            finally
            {
                SDL.SDL_DestroySurface(surface);
            }
        }
    }
}
