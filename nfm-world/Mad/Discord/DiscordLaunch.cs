using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using NFMWorldLibrary;

namespace NFMWorld.Discord;

/// <summary>Tells Discord how to start this copy of the game when an invite is accepted while it is closed.</summary>
public static class DiscordLaunch
{
    /// <summary>Discord starts the game from its own folder, so the game has to move to its own.</summary>
    public const string Argument = "--from-discord";

    public static void Register(string clientId)
    {
        // Under "dotnet game.dll" the path is the host's, which cannot start the game by itself.
        if (System.Environment.ProcessPath is not { } path
            || Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return;

        var scheme = $"discord-{clientId}";
        var command = $"\"{path}\" {Argument}";

        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{scheme}");
                key.SetValue(null, "URL:NFM World");
                key.SetValue("URL Protocol", "");
                using var open = key.CreateSubKey(@"shell\open\command");
                open.SetValue(null, command);
            }
            else if (OperatingSystem.IsMacOS())
            {
                var folder = Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
                    "Library/Application Support/discord/games"
                );
                Directory.CreateDirectory(folder);
                File.WriteAllText(
                    Path.Combine(folder, clientId + ".json"),
                    $"{{\"command\":\"{JsonEncodedText.Encode(command)}\"}}"
                );
            }
            else if (OperatingSystem.IsLinux())
            {
                var folder = Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                    "applications"
                );
                Directory.CreateDirectory(folder);
                File.WriteAllText(
                    Path.Combine(folder, scheme + ".desktop"),
                    $"[Desktop Entry]\nType=Application\nName=NFM World\nExec={command}\nNoDisplay=true\n"
                    + $"MimeType=x-scheme-handler/{scheme};\n"
                );
                using var process = Process.Start("xdg-mime", ["default", scheme + ".desktop", "x-scheme-handler/" + scheme]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or System.ComponentModel.Win32Exception)
        {
            Logging.Debug($"[Discord] Could not register the game: {ex.Message}");
        }
    }
}
