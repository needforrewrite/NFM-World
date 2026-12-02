using System.Runtime.InteropServices;
using System.Text;

namespace NFMWorld.Updates;

internal static unsafe partial class DesktopInstallWindow
{
    private const string Title = "NFM World Updater";
    private const int Width = 480, Height = 160;

    internal static void Run(InstallProgress progress, Task install)
    {
        var info = progress.Window.GetAwaiter().GetResult();
        nint library = 0, window = 0, renderer = 0;
        Sdl? sdl = null;

        try
        {
            if (info.LibraryPath is not null)
            {
                library = NativeLibrary.Load(info.LibraryPath);
                sdl = new Sdl(library);
                sdl.SetMainReady();

                if (sdl.Init(0x20) == 0) // SDL_INIT_VIDEO

                    throw sdl.Error();

                fixed (byte* title = "NFM World Updater"u8)
                    window = sdl.CreateWindow(title, Width, Height, 0);

                if (window == 0)

                    throw sdl.Error();
                fixed (byte* driver = "software"u8)
                    renderer = sdl.CreateRenderer(window, driver);

                if (renderer == 0)

                    throw sdl.Error();
                sdl.RaiseWindow(window);

                do
                {
                    sdl.PumpEvents();
                    sdl.FlushEvents(0, 0xffff);
                    Draw(sdl, renderer, info.Target, progress.Current);
                    Thread.Sleep(33);
                } while (!install.IsCompleted);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Updater window: {ex.Message}");
        }

        try
        {
            install.GetAwaiter().GetResult();

            if (progress.Failure is { } error)
            {
                var message = error.LogPath is { } path ? $"{error.Message}\n\nUpdater log:\n{path}" : error.Message;
                ShowFailure(sdl, window, message);
            }
        }
        finally
        {
            if (renderer != 0)
                sdl!.DestroyRenderer(renderer);
            if (window != 0)
                sdl!.DestroyWindow(window);
            if (sdl is not null)
                sdl.Quit();
            if (library != 0)
                NativeLibrary.Free(library);
        }
    }

    private static void Draw(Sdl sdl, nint renderer, string target, InstallProgress.Frame frame)
    {
        sdl.SetColor(renderer, 15, 24, 42, 255);
        sdl.Clear(renderer);

        sdl.SetColor(renderer, 151, 191, 255, 255);
        sdl.SetScale(renderer, 2, 2);
        Text(sdl, renderer, 12, 12, "Installing NFM World");
        sdl.SetScale(renderer, 1, 1);
        Text(sdl, renderer, 24, 48, target);

        sdl.SetColor(renderer, 230, 239, 255, 255);
        Text(sdl, renderer, 24, 78, frame.Detail);
        if (frame.Percentage is { } percentage)
            Text(sdl, renderer, Width - 56, 78, $"{percentage}%");

        const int track = Width - 48;
        var bounds = new Rect { X = 24, Y = 103, Width = track, Height = 11 };
        sdl.SetColor(renderer, 41, 58, 87, 255);
        sdl.FillRect(renderer, &bounds);

        if (frame.Percentage is { } progress)
            bounds.Width = track * progress / 100f;
        else
        {
            bounds.Width = 72;
            bounds.X += (float)((1 - Math.Cos(Environment.TickCount64 / 350.0)) * (track - bounds.Width) / 2);
        }

        sdl.SetColor(renderer, 95, 155, 248, 255);
        sdl.FillRect(renderer, &bounds);

        sdl.SetColor(renderer, 192, 212, 242, 255);
        Text(sdl, renderer, 24, 132, "NFM World will reopen when the update is ready.");
        sdl.Present(renderer);
    }

    private static void Text(Sdl sdl, nint renderer, float x, float y, string text)
    {
        fixed (byte* bytes = Encoding.UTF8.GetBytes(text + '\0'))
            sdl.DrawText(renderer, x, y, bytes);
    }

    private static void ShowFailure(Sdl? sdl, nint window, string message)
    {
        const string title = Title + " - Update failed";

        if (sdl is not null)
        {
            fixed (byte* caption = "NFM World Updater - Update failed"u8)

            fixed (byte* text = Encoding.UTF8.GetBytes(message + '\0'))
            {
                if (sdl.ShowMessage(0x10, caption, text, window) != 0) // SDL_MESSAGEBOX_ERROR

                    return;
            }
        }

        if (OperatingSystem.IsWindows())
            MessageBox(0, message, title, 0x00010010); // MB_SETFOREGROUND | MB_ICONERROR
        else
            Console.Error.WriteLine($"{title}: {message}");
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MessageBox(nint window, string text, string title, uint type);

    private struct Rect
    {
        public float X, Y, Width, Height;
    }

    private sealed class Sdl(nint library)
    {
        internal readonly delegate* unmanaged [Cdecl]<void> SetMainReady = (delegate* unmanaged [Cdecl]<void>)NativeLibrary
            .GetExport(library, "SDL_SetMainReady");

        internal readonly delegate* unmanaged [Cdecl]<uint, byte> Init = (delegate* unmanaged [Cdecl]<uint, byte>)NativeLibrary
            .GetExport(library, "SDL_Init");

        internal readonly delegate* unmanaged [Cdecl]<void> Quit = (delegate* unmanaged [Cdecl]<void>)NativeLibrary
            .GetExport(library, "SDL_Quit");

        internal readonly delegate* unmanaged [Cdecl]<nint> GetError = (delegate* unmanaged [Cdecl]<nint>)NativeLibrary
            .GetExport(library, "SDL_GetError");

        internal readonly delegate* unmanaged [Cdecl]<byte*, int, int, ulong, nint> CreateWindow =
            (delegate* unmanaged [Cdecl]<byte*, int, int, ulong, nint>)NativeLibrary.GetExport(library, "SDL_CreateWindow");

        internal readonly delegate* unmanaged [Cdecl]<nint, byte> RaiseWindow = (delegate* unmanaged [Cdecl]<nint,
            byte>)NativeLibrary.GetExport(library, "SDL_RaiseWindow");

        internal readonly delegate* unmanaged [Cdecl]<nint, void> DestroyWindow = (delegate* unmanaged [Cdecl]<nint,
            void>)NativeLibrary.GetExport(library, "SDL_DestroyWindow");

        internal readonly delegate* unmanaged [Cdecl]<nint, byte*, nint> CreateRenderer = (delegate* unmanaged [Cdecl]<nint,
            byte*, nint>)NativeLibrary.GetExport(library, "SDL_CreateRenderer");

        internal readonly delegate* unmanaged [Cdecl]<nint, void> DestroyRenderer = (delegate* unmanaged [Cdecl]<nint,
            void>)NativeLibrary.GetExport(library, "SDL_DestroyRenderer");

        internal readonly delegate* unmanaged [Cdecl]<void> PumpEvents = (delegate* unmanaged [Cdecl]<void>)NativeLibrary
            .GetExport(library, "SDL_PumpEvents");

        internal readonly delegate* unmanaged [Cdecl]<uint, uint, void> FlushEvents = (delegate* unmanaged [Cdecl]<uint, uint,
            void>)NativeLibrary.GetExport(library, "SDL_FlushEvents");

        internal readonly delegate* unmanaged [Cdecl]<nint, byte, byte, byte, byte, byte> SetColor =
            (delegate* unmanaged [Cdecl]<nint, byte, byte, byte, byte, byte>)NativeLibrary.GetExport(
                library,
                "SDL_SetRenderDrawColor"
            );

        internal readonly delegate* unmanaged [Cdecl]<nint, byte> Clear = (delegate* unmanaged [Cdecl]<nint, byte>)NativeLibrary
            .GetExport(library, "SDL_RenderClear");

        internal readonly delegate* unmanaged [Cdecl]<nint, float, float, byte> SetScale = (delegate* unmanaged [Cdecl]<nint,
            float, float, byte>)NativeLibrary.GetExport(library, "SDL_SetRenderScale");

        internal readonly delegate* unmanaged [Cdecl]<nint, float, float, byte*, byte> DrawText =
            (delegate* unmanaged [Cdecl]<nint, float, float, byte*, byte>)NativeLibrary.GetExport(library, "SDL_RenderDebugText");

        internal readonly delegate* unmanaged [Cdecl]<nint, Rect*, byte> FillRect = (delegate* unmanaged [Cdecl]<nint, Rect*,
            byte>)NativeLibrary.GetExport(library, "SDL_RenderFillRect");

        internal readonly delegate* unmanaged [Cdecl]<nint, byte> Present = (delegate* unmanaged [Cdecl]<nint, byte>)NativeLibrary
            .GetExport(library, "SDL_RenderPresent");

        internal readonly delegate* unmanaged [Cdecl]<uint, byte*, byte*, nint, byte> ShowMessage =
            (delegate* unmanaged [Cdecl]<uint, byte*, byte*, nint, byte>)NativeLibrary.GetExport(
                library,
                "SDL_ShowSimpleMessageBox"
            );

        internal IOException Error() => new(Marshal.PtrToStringUTF8(GetError()) ?? "SDL could not open the updater window.");
    }
}
